using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.TestSequence;


public enum TestSequenceState
{
    Idle,
    Running,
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
    private readonly IModbusClient?   _modbus;
    private readonly ProtocolTimings  _timings;
    private readonly TestDataRecorder _recorder = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;

    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private int _startFlag; // 0=空闲, 1=运行中

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;
    private int? _currentVelocityCmd;
    private int? _currentPositionCmd;
    private int? _currentTorqueCmd;

    // 当前负载步骤信息（供记录器使用）
    private int    _currentLoadStep;
    private string _currentLoadDesc = "";
    // 最近一次 Modbus 轮询值
    private ushort[]? _latestModbusValues;
    // 最近一次扭矩传感器解析值
    private TorqueSensorTelemetry? _latestSensorTelemetry;

    // 防抖：记录各报警类型上次触发时间，同类型 30s 内不重复触发
    private static readonly TimeSpan AlarmCooldown = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, DateTime> _lastAlarmTime = new();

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

    public TestSequenceEngine(IMotorController motor, ProtocolTimings timings, IModbusClient? modbus = null)
    {
        _motor   = motor;
        _timings = timings;
        _modbus  = modbus;
        _motor.DataUpdated += OnDataUpdated;
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _latestData = data;
    }

    public void Start(TestConfig config)
    {
        if (Interlocked.CompareExchange(ref _startFlag, 1, 0) != 0) return;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CompletedLoops = 0;
        TotalElapsedS = 0;
        HasThresholdAlarm = false;
        LastAlarm = null;
        _currentVelocityCmd = null;
        _currentPositionCmd = null;
        _currentTorqueCmd = null;
        _latestModbusValues = null;
        _latestSensorTelemetry = null;
        _lastAlarmTime.Clear();

        // 只有设置了记录文件路径时才打开记录器
        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
        {
            var recRegs = config.ModbusEnabled ? config.ModbusRecordRegisters : null;
            _recorder.Open(config.RecordFilePath, config.Mode, recRegs,
                config.ModbusEnabled && config.SensorEnabled);
        }

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _task?.Wait(TimeSpan.FromSeconds(2));
    }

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

            // 带载序列模式：按步骤驱动，每步设定负载并运行指定时间
            if (config.ModbusEnabled && config.DynamometerEnabled && _modbus is not null && config.LoadSteps.Count > 0)
            {
                await RunLoadSequenceAsync(config, ct);
            }
            else
            {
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
            Interlocked.Exchange(ref _startFlag, 0);
        }
    }

    /// <summary>
    /// 带载序列模式：按 LoadSteps 顺序执行，每步写 Modbus 寄存器设定负载，
    /// 电机按 config.Mode 持续运行 DurationS 秒后切换下一步，全部完成后结束。
    /// </summary>
    private async Task RunLoadSequenceAsync(TestConfig config, CancellationToken ct)
    {
        // 先启动电机运动（根据模式）
        switch (config.Mode)
        {
            case TestMode.Velocity:
                _velocityEngine = new VelocityCycleEngine(
                    async (rpm, t) => { _currentVelocityCmd = rpm; return await _motor.SetVelocityAsync(rpm, t); },
                    () => _latestData.ActualVelocity,
                    _timings);
                _velocityEngine.StatusChanged += _ => { };
                _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 0);
                break;
            case TestMode.Position:
                _positionEngine = new PositionCycleEngine(
                    async (pos, t) => { _currentPositionCmd = pos; return await _motor.SetPositionAsync(pos, t); },
                    async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
                    async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
                    async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
                    () => _latestData.UserPosition,
                    () => _latestData.ActualVelocity,
                    _timings);
                _positionEngine.StatusChanged += _ => { };
                _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 0,
                    config.ProfileVelocity, config.AccelMs, config.DecelMs);
                break;
            case TestMode.Torque:
                _currentTorqueCmd = config.TargetTorque;
                await _motor.SetTorqueAsync(config.TargetTorque, ct);
                break;
        }

        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));

        for (int i = 0; i < config.LoadSteps.Count && !ct.IsCancellationRequested; i++)
        {
            var step = config.LoadSteps[i];
            _currentLoadStep = step.StepIndex;
            _currentLoadDesc = step.Description;

            // 写 Modbus 寄存器设定负载
            try
            {
                await _modbus!.WriteRegisterAsync(config.DynamometerSlaveId, step.Register, step.Value, ct);
            }
            catch (Exception ex)
            {
                // Modbus 写失败不中断测试，记录到进度文本
                _currentLoadDesc = $"{step.Description}[写入失败:{ex.Message}]";
            }

            SetState(TestSequenceState.Running, step.DurationS);

            // 等待本步骤持续时间，期间持续采集数据
            var stepEnd = DateTime.Now.AddSeconds(step.DurationS);
            var lastCollect = DateTime.MinValue;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

            while (!ct.IsCancellationRequested && DateTime.Now < stepEnd)
            {
                TotalElapsedS  = (DateTime.Now - _runStartTime).TotalSeconds;
                PhaseElapsedS  = step.DurationS - (stepEnd - DateTime.Now).TotalSeconds;
                StateChanged?.Invoke();

                CheckThresholds(config);

                var now = DateTime.Now;
                if (_recorder.IsOpen && now - lastCollect >= collectInterval)
                {
                    await PollPeripheralDataAsync(config, ct);

                    _recorder.Record(step.StepIndex, config.Mode.ToString(), _latestData, TotalElapsedS,
                        _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd,
                        _currentLoadStep, _currentLoadDesc, _latestModbusValues, _latestSensorTelemetry);
                    lastCollect = now;
                }

                await timer.WaitForNextTickAsync(ct);
            }

            CompletedLoops = i + 1;
            StateChanged?.Invoke();
        }
    }

    /// <summary>速度模式：正反转循环，每次循环 = 一次完整正反转周期</summary>
    private async Task RunVelocityModeAsync(TestConfig config, CancellationToken ct)
    {
        int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

        _velocityEngine = new VelocityCycleEngine(
            async (rpm, t) =>
            {
                _currentVelocityCmd = rpm;
                return await _motor.SetVelocityAsync(rpm, t);
            },
            () => _latestData.ActualVelocity,
            _timings);

        _velocityEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            // 运行阶段：启动一次正反转周期，等待完成
            SetState(TestSequenceState.Running, 0);
            _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 1);
            await WaitForCycleCompleteAsync(ct, loop, config.CollectionTimeS, config,
                "Velocity", () => _velocityEngine is { IsRunning: false });

            if (ct.IsCancellationRequested) break;

            CheckThresholds(config);
            _recorder.Flush();

            CompletedLoops = loop;
            StateChanged?.Invoke();
        }
    }

    /// <summary>等待循环完成（通用方法）</summary>
    private async Task WaitForCycleCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS,
        TestConfig config, string mode, Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        var lastCollect = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            CheckThresholds(config);

            var now = DateTime.Now;
            if (_recorder.IsOpen && now - lastCollect >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, mode, _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
                lastCollect = now;
            }

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>力矩模式：持续输出转矩，直到用户停止</summary>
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
            () => _latestData.ActualVelocity,
            _timings);

        _positionEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            SetState(TestSequenceState.Running, 0);
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            await WaitForCycleCompleteAsync(ct, loop, config.CollectionTimeS, config,
                "Position", () => _positionEngine is { IsRunning: false });

            if (ct.IsCancellationRequested) break;

            CheckThresholds(config);
            _recorder.Flush();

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

        var interval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(interval);
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (_recorder.IsOpen)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(1, "Torque", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
            }

            CheckThresholds(config);
            await timer.WaitForNextTickAsync(ct);
        }
    }


    /// <summary>等待位置运动完成</summary>
    private async Task WaitForPositionCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS, TestConfig config)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        var lastCollect = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            CheckThresholds(config);

            var now = DateTime.Now;
            if (_recorder.IsOpen && now - lastCollect >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, "Position", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
                lastCollect = now;
            }

            if (_positionEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private async Task PollPeripheralDataAsync(TestConfig config, CancellationToken ct)
    {
        if (!config.ModbusEnabled || _modbus is null)
        {
            _latestModbusValues = null;
            _latestSensorTelemetry = null;
            return;
        }

        if (config.SensorEnabled)
        {
            try
            {
                var registerCount = config.SensorRegisterCount > 0
                    ? config.SensorRegisterCount
                    : TorqueSensorRegisterParser.DefaultRegisterCount;
                var startAddress = config.SensorStartRegister;
                var vals = await _modbus.ReadHoldingRegistersAsync(config.SensorSlaveId, startAddress, registerCount, ct);
                _latestSensorTelemetry = TorqueSensorRegisterParser.Parse(vals);
            }
            catch
            {
                _latestSensorTelemetry = null;
            }
        }
        else
        {
            _latestSensorTelemetry = null;
        }

        if (config.ModbusRecordRegisters.Count > 0)
        {
            try
            {
                byte recordSlaveId = config.SensorEnabled ? config.SensorSlaveId : config.DynamometerSlaveId;
                _latestModbusValues = await _modbus.ReadHoldingRegistersAsync(
                    recordSlaveId,
                    config.ModbusRecordRegisters[0],
                    (ushort)config.ModbusRecordRegisters.Count, ct);
            }
            catch
            {
                _latestModbusValues = null;
            }
        }
        else
        {
            _latestModbusValues = null;
        }
    }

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

        var now = DateTime.Now;
        if (_lastAlarmTime.TryGetValue(alarm.Type, out var last) && now - last < AlarmCooldown)
            return;

        _lastAlarmTime[alarm.Type] = now;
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
        _cts?.Cancel();
        _task?.Wait(TimeSpan.FromSeconds(2));
        _cts?.Dispose();
        _motor.DataUpdated -= OnDataUpdated;
        _velocityEngine?.Dispose();
        _positionEngine?.Dispose();
        _recorder.Dispose();
    }
}
