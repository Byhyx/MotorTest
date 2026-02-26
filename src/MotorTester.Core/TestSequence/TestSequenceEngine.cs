using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.TestSequence;

public enum TestSequenceState
{
    Idle,
    Running,   // 电机运行中
    Stopping,  // 正在减速停止
    Waiting,   // 停止等待中（计时 StopTimeS）
    Collecting, // 数据收集中
}

/// <summary>
/// 耐久测试序列引擎
/// - 支持速度模式（正反转循环）、位置模式（往复运动）、力矩模式
/// - 阈值监测：电流、转矩、温度超限时触发事件
/// - 数据采集：在指定时间内记录详细数据到 CSV
/// </summary>
public sealed class TestSequenceEngine : IDisposable
{
    private readonly IMotorController _motor;
    private readonly TestDataRecorder _recorder = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;

    private CancellationTokenSource _cts = new();
    private Task _task = Task.CompletedTask;

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;
    private int? _currentVelocityCmd;
    private int? _currentPositionCmd;
    private short? _currentTorqueCmd;

    public TestSequenceState State { get; private set; } = TestSequenceState.Idle;
    public int CompletedLoops { get; private set; }
    public double PhaseElapsedS { get; private set; }
    public double PhaseTotalS { get; private set; }
    public double TotalElapsedS { get; private set; }
    public bool HasThresholdAlarm { get; private set; }
    public ThresholdAlarm? LastAlarm { get; private set; }

    /// <summary>状态/进度变化通知（后台线程触发，需自行 Dispatch 到 UI）</summary>
    public event Action? StateChanged;

    /// <summary>阈值超限报警通知</summary>
    public event Action<ThresholdAlarm>? ThresholdExceeded;

    public TestSequenceEngine(IMotorController motor)
    {
        _motor = motor;
        _motor.DataUpdated += OnDataUpdated;
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _latestData = data;
    }

    public void Start(TestConfig config)
    {
        if (State != TestSequenceState.Idle) return;

        _cts = new CancellationTokenSource();
        CompletedLoops = 0;
        TotalElapsedS = 0;
        HasThresholdAlarm = false;
        LastAlarm = null;
        _currentVelocityCmd = null;
        _currentPositionCmd = null;
        _currentTorqueCmd = null;

        // 只有设置了记录文件路径时才打开记录器
        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
            _recorder.Open(config.RecordFilePath, config.Mode);

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop() => _cts.Cancel();

    private async Task RunAsync(TestConfig config, CancellationToken ct)
    {
        try
        {
            // 确保电机已使能
            if (!await _motor.EnableAsync(ct))
            {
                SetState(TestSequenceState.Idle, 0);
                return;
            }

            _runStartTime = DateTime.Now;

            // 根据模式设置对应的操作模式
            switch (config.Mode)
            {
                case TestMode.Velocity:
                    await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                    break;
                case TestMode.Position:
                    await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                    // 设置位置模式参数
                    if (config.ProfileVelocity > 0)
                        await _motor.SetProfileVelocityAsync(config.ProfileVelocity, ct);
                    if (config.AccelMs > 0)
                        await _motor.SetProfileAccelAsync(config.AccelMs, ct);
                    if (config.DecelMs > 0)
                        await _motor.SetProfileDecelAsync(config.DecelMs, ct);
                    break;
                case TestMode.Torque:
                    await _motor.SetModeAsync(Cia402Mode.ProfileTorque, ct);
                    await _motor.SetTorqueMaxSpeedAsync(config.TorqueMaxSpeed, ct);
                    await _motor.SetTorqueRampAsync(config.TorqueRampMs, ct);
                    break;
            }

            switch (config.Mode)
            {
                case TestMode.Velocity:
                    await RunVelocityModeAsync(config, ct);
                    break;
                case TestMode.Position:
                    await RunPositionModeAsync(config, ct);
                    break;
                case TestMode.Torque:
                    await RunTorqueModeAsync(config, ct);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { await _motor.StopAsync(); } catch { }
            _velocityEngine?.Dispose();
            _velocityEngine = null;
            _positionEngine?.Dispose();
            _positionEngine = null;
            _recorder.Close();
            SetState(TestSequenceState.Idle, 0);
        }
    }

    /// <summary>速度模式：正反转循环，每次循环 = 一次完整正反转周期</summary>
    private async Task RunVelocityModeAsync(TestConfig config, CancellationToken ct)
    {
        int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

        _velocityEngine = new VelocityCycleEngine(async (rpm, t) =>
        {
            _currentVelocityCmd = rpm;
            return await _motor.SetVelocityAsync(rpm, t);
        });

        _velocityEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            // 运行阶段：启动一次正反转周期，等待完成
            SetState(TestSequenceState.Running, 0);
            _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 1);
            await WaitForVelocityCycleCompleteAsync(ct, loop, config.CollectionTimeS, config);

            if (ct.IsCancellationRequested) break;

            // 停止阶段
            SetState(TestSequenceState.Stopping, 0);
            _velocityEngine.Stop();
            await _motor.StopAsync(ct);
            CheckThresholds(config);
            _recorder.Flush();

            // 等待阶段
            SetState(TestSequenceState.Waiting, config.StopTimeS);
            await RunWithTimerAsync(config.StopTimeS, ct, loop, "Waiting", config.CollectionTimeS, config);

            if (ct.IsCancellationRequested) break;

            CompletedLoops = loop;
            StateChanged?.Invoke();
        }
    }

    /// <summary>等待速度循环完成（一次正反转周期）</summary>
    private async Task WaitForVelocityCycleCompleteAsync(CancellationToken ct, int loop, int collectionTimeS, TestConfig config)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (_recorder.IsOpen && (collectionTimeS <= 0 || TotalElapsedS <= collectionTimeS))
                _recorder.Record(loop, "Velocity", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd);

            CheckThresholds(config);

            if (_velocityEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>位置模式：往复运动</summary>
    private async Task RunPositionModeAsync(TestConfig config, CancellationToken ct)
    {
        int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

        _positionEngine = new PositionCycleEngine(
            async (pos, t) =>
            {
                _currentPositionCmd = pos;
                return await _motor.SetPositionAsync(pos, t);
            },
            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
            () => _latestData.UserPosition,
            () => _latestData.ActualVelocity);

        _positionEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            SetState(TestSequenceState.Running, 0);
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            // 等待位置运动完成
            await WaitForPositionCompleteAsync(ct, loop, config.CollectionTimeS, config);

            if (ct.IsCancellationRequested) break;

            // 停止阶段
            SetState(TestSequenceState.Stopping, 0);
            _positionEngine.Stop();
            await _motor.StopAsync(ct);
            CheckThresholds(config);
            _recorder.Flush();

            // 等待阶段
            SetState(TestSequenceState.Waiting, config.StopTimeS);
            await RunWithTimerAsync(config.StopTimeS, ct, loop, "Waiting", config.CollectionTimeS, config);

            if (ct.IsCancellationRequested) break;

            CompletedLoops = loop;
            StateChanged?.Invoke();
        }
    }

    /// <summary>力矩模式：持续输出转矩，直到用户停止</summary>
    private async Task RunTorqueModeAsync(TestConfig config, CancellationToken ct)
    {
        SetState(TestSequenceState.Running, 0);
        _currentTorqueCmd = config.TargetTorque;
        await _motor.SetTorqueAsync(config.TargetTorque, ct);

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (_recorder.IsOpen && (config.CollectionTimeS <= 0 || TotalElapsedS <= config.CollectionTimeS))
                _recorder.Record(1, "Torque", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd);

            CheckThresholds(config);
            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>带计时器的运行循环</summary>
    private async Task RunWithTimerAsync(int totalS, CancellationToken ct, int loop, string phase, int collectionTimeS, TestConfig config)
    {
        if (totalS <= 0) return;

        PhaseTotalS = totalS;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));

        while (!ct.IsCancellationRequested)
        {
            PhaseElapsedS = sw.Elapsed.TotalSeconds;
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            StateChanged?.Invoke();

            // 记录数据：如果设置了采集时间，则只在采集时间内记录
            if (_recorder.IsOpen)
            {
                if (collectionTimeS <= 0 || TotalElapsedS <= collectionTimeS)
                {
                    _recorder.Record(loop, phase, _latestData, TotalElapsedS,
                        _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd);
                }
            }

            // 检查阈值
            CheckThresholds(config);

            if (PhaseElapsedS >= totalS) break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>等待位置运动完成</summary>
    private async Task WaitForPositionCompleteAsync(CancellationToken ct, int loop, int collectionTimeS, TestConfig config)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            // 检查阈值
            CheckThresholds(config);

            // 记录数据
            if (_recorder.IsOpen)
            {
                if (collectionTimeS <= 0 || TotalElapsedS <= collectionTimeS)
                {
                    _recorder.Record(loop, "Position", _latestData, TotalElapsedS,
                        _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd);
                }
            }

            // 检查位置循环是否完成
            if (_positionEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private void CheckThresholdsPhase(int totalS, CancellationToken ct) { }

    /// <summary>检查阈值并触发报警</summary>
    private void CheckThresholds(TestConfig config)
    {
        var data = _latestData;

        // 电流 (A) = 实际电流 × 0.1
        double currentA = data.ActualCurrent * 0.1;
        if (currentA > config.CurrentThreshold)
        {
            var alarm = new ThresholdAlarm("电流", currentA, config.CurrentThreshold);
            TriggerAlarm(alarm);
        }

        // 转矩 (%) = 实际转矩 / 10 (假设 1000 = 100%)
        double torquePct = data.ActualTorque / 10.0;
        if (torquePct > config.TorqueThreshold)
        {
            var alarm = new ThresholdAlarm("转矩", torquePct, config.TorqueThreshold);
            TriggerAlarm(alarm);
        }

        // 温度 (℃) - 取线圈温度和模块温度的最大值
        double maxTemp = Math.Max(data.CoilTemperature, data.ModuleTemperature);
        if (maxTemp > config.TemperatureThreshold)
        {
            var alarm = new ThresholdAlarm("温度", maxTemp, config.TemperatureThreshold);
            TriggerAlarm(alarm);
        }

        // 母线电压 (V) — BusVoltage=0 表示数据未就绪，跳过检测
        if (data.BusVoltage > 0)
        {
            if (data.BusVoltage < config.VoltageMinThreshold)
            {
                var alarm = new ThresholdAlarm("母线电压低", data.BusVoltage, config.VoltageMinThreshold);
                TriggerAlarm(alarm);
            }
            else if (data.BusVoltage > config.VoltageMaxThreshold)
            {
                var alarm = new ThresholdAlarm("母线电压高", data.BusVoltage, config.VoltageMaxThreshold);
                TriggerAlarm(alarm);
            }
        }
    }

    private void TriggerAlarm(ThresholdAlarm alarm)
    {
        HasThresholdAlarm = true;
        LastAlarm = alarm;
        ThresholdExceeded?.Invoke(alarm);
    }

    private void SetState(TestSequenceState s, double totalS)
    {
        State = s;
        PhaseElapsedS = 0;
        PhaseTotalS = totalS;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _motor.DataUpdated -= OnDataUpdated;
        _velocityEngine?.Dispose();
        _positionEngine?.Dispose();
        _recorder.Dispose();
    }
}
