using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Protocols;
using MotorTester.Core.Safety;
using System.IO;

namespace MotorTester.Core.TestSequence;


public enum TestSequenceState
{
    Idle,
    Running,
}

/// <summary>
/// 鑰愪箙娴嬭瘯搴忓垪寮曟搸
/// - 鏀寔閫熷害妯″紡锛堟鍙嶈浆寰幆锛夈€佷綅缃ā寮忥紙寰€澶嶈繍鍔級銆佸姏鐭╂ā寮?
/// - 闃堝€肩洃娴嬶細鐢垫祦銆佽浆鐭┿€佹俯搴﹁秴闄愭椂瑙﹀彂浜嬩欢
/// - 鏁版嵁閲囬泦锛氬湪鎸囧畾鏃堕棿鍐呰褰曡缁嗘暟鎹埌 CSV
/// </summary>
public sealed class TestSequenceEngine : IDisposable
{
    private readonly IMotorController _motor;
    private readonly IModbusClient?   _modbus;
    private readonly ISdoClient? _sdo;
    private readonly ITorqueTelemetryCache? _torqueTelemetryCache;
    private readonly ITorqueSensorReader? _torqueSensorReader;
    private readonly ProtocolTimings  _timings;
    private readonly RequestIntervalGate _dynamometerWriteGate = new(TimeSpan.FromMilliseconds(100));
    private readonly TestDataRecorder _recorder = new();
    private readonly ThresholdDetector _thresholdDetector = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;
    private volatile bool _hasRealtimeData;
    private DateTime _lastCollectUtc = DateTime.MinValue;

    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private int _startFlag; // 0=绌洪棽, 1=杩愯涓?

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;

    // Current load-step metadata (used by recorder).
    private int _currentLoadStep;
    private string _currentLoadDesc = "";
    private double? _currentSequenceTorqueSetting;
    // Latest Modbus polling values.
    private ushort[]? _latestModbusValues;
    // Latest torque-sensor telemetry values.
    private TorqueSensorReading? _latestSensorTelemetry;
    private ThresholdSettings _thresholdSettings = new();
    private bool _thresholdTriggered;
    private bool _recordInternalEncoder;

    private static readonly TimeSpan SensorTelemetryCacheMaxAge = TimeSpan.FromMilliseconds(600);

    public TestSequenceState State { get; private set; } = TestSequenceState.Idle;
    public int CompletedLoops { get; private set; }
    public double PhaseElapsedS { get; private set; }
    public double PhaseTotalS { get; private set; }
    public double TotalElapsedS { get; private set; }
    public bool HasThresholdAlarm { get; private set; }
    public ThresholdViolation? LastAlarm { get; private set; }

    /// <summary>鐘舵€?杩涘害鍙樺寲閫氱煡锛堝悗鍙扮嚎绋嬭Е鍙戯紝闇€鑷 Dispatch 鍒?UI锛?/summary>
    public event Action? StateChanged;

    /// <summary>闃堝€艰秴闄愭姤璀﹂€氱煡</summary>
    public event Action<ThresholdViolation>? ThresholdExceeded;

    public TestSequenceEngine(
        IMotorController motor,
        ProtocolTimings timings,
        ISdoClient? sdo = null,
        IModbusClient? modbus = null,
        ITorqueTelemetryCache? torqueTelemetryCache = null,
        ITorqueSensorReader? torqueSensorReader = null)
    {
        _motor = motor;
        _timings = timings;
        _sdo = sdo;
        _modbus = modbus;
        _torqueTelemetryCache = torqueTelemetryCache;
        _torqueSensorReader = torqueSensorReader;
        _motor.DataUpdated += OnDataUpdated;
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _latestData = data with { InternalEncoder = _latestData.InternalEncoder };
        _hasRealtimeData = true;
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
        _latestModbusValues = null;
        _latestSensorTelemetry = null;
        _currentSequenceTorqueSetting = null;
        _thresholdSettings = config.Thresholds;
        _thresholdTriggered = false;
        _hasRealtimeData = false;
        _lastCollectUtc = DateTime.MinValue;
        _recordInternalEncoder = config.RecordFields.Count == 0
                                 || config.RecordFields.Contains("InternalEncoder", StringComparer.Ordinal);

        // 鍙湁璁剧疆浜嗚褰曟枃浠惰矾寰勬椂鎵嶆墦寮€璁板綍鍣?
        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
        {
            var recRegs = config.ModbusEnabled ? config.ModbusRecordRegisters : null;
            _recorder.Open(config.RecordFilePath, config.Mode, config.RecordFields, recRegs,
                config.ModbusEnabled, config.ModbusEnabled && config.SensorEnabled);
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
            try
            {
                await _motor.ConfigureTpdoAsync(ct);
                await WaitForFirstRealtimeDataAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // TPDO 配置失败时保持兼容：继续执行测试流程，但记录数据可能不完整。
            }

            // 纭繚鐢垫満宸蹭娇鑳?
            if (!await _motor.EnableAsync(ct))
            {
                SetState(TestSequenceState.Idle, 0);
                return;
            }

            _runStartTime = DateTime.Now;

            // 鏍规嵁妯″紡璁剧疆瀵瑰簲鐨勬搷浣滄ā寮?
            switch (config.Mode)
            {
                case TestMode.Velocity:
                    await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                    break;
                case TestMode.Position:
                    await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                    // 璁剧疆浣嶇疆妯″紡鍙傛暟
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

            // 甯﹁浇搴忓垪妯″紡锛氭寜姝ラ椹卞姩锛屾瘡姝ヨ瀹氳礋杞藉苟杩愯鎸囧畾鏃堕棿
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
            try { await _motor.StopAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TestSequenceEngine StopAsync failed: {ex}");
            }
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
    /// 负载序列模式：按 LoadSteps 顺序执行。
    /// 每个步骤按小时运行；时间仅作为边界，必须先完成一个完整运动周期，
    /// 再判断是否超时并进入下一步骤。
    /// </summary>
    private async Task RunLoadSequenceAsync(TestConfig config, CancellationToken ct)
    {
        // 按模式初始化运动引擎（每步按“完整周期”循环执行）
        switch (config.Mode)
        {
            case TestMode.Velocity:
                _velocityEngine = new VelocityCycleEngine(
                    async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
                    () => _latestData.ActualVelocity,
                    _timings);
                _velocityEngine.StatusChanged += _ => { };
                break;
            case TestMode.Position:
                _positionEngine = new PositionCycleEngine(
                    async (pos, t) => await _motor.SetPositionAsync(pos, t),
                    async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
                    async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
                    async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
                    () => _latestData.UserPosition,
                    () => _latestData.ActualVelocity,
                    _timings);
                _positionEngine.StatusChanged += _ => { };
                break;
            case TestMode.Torque:
                await _motor.SetTorqueAsync(config.TargetTorque, ct);
                break;
        }

        for (int i = 0; i < config.LoadSteps.Count && !ct.IsCancellationRequested; i++)
        {
            var step = config.LoadSteps[i];
            _currentLoadStep = step.StepIndex;
            _currentLoadDesc = step.Description;
            _currentSequenceTorqueSetting = step.TargetTorqueNm ?? step.Value;

            // 鍐?Modbus 瀵勫瓨鍣ㄨ瀹氳礋杞?
            try
            {
                var stepSlaveId = step.SlaveId == 0 ? config.DynamometerSlaveId : step.SlaveId;
                var stepRegister = step.Register == 0 ? config.DynamometerTorqueRegister : step.Register;
                ushort writeValue = step.Value;
                if (step.TargetTorqueNm is double targetTorqueNm)
                {
                    if (!TryMapDynamometerStep(config.DynamometerTorqueTable, targetTorqueNm, out writeValue, out var mappedTorqueNm))
                    {
                        if (config.DynamometerTorqueTable.Count == 0)
                            throw new InvalidOperationException("当前步骤使用了 TargetTorqueNm，但未加载有效量程表。");

                        var minTorqueNm = config.DynamometerTorqueTable.Min(p => p.TorqueNm);
                        var maxTorqueNm = config.DynamometerTorqueTable.Max(p => p.TorqueNm);
                        throw new InvalidOperationException(
                            $"当前设置值超量程: 目标扭矩={targetTorqueNm:F3}Nm, 量程表范围={minTorqueNm:F3}~{maxTorqueNm:F3}Nm");
                    }

                    _currentLoadDesc = $"{step.Description}[目标={targetTorqueNm:F3}Nm, 阶数={writeValue}, 表值={mappedTorqueNm:F3}Nm]";
                }

                await WriteDynamometerStepWithRetryAsync(stepSlaveId, stepRegister, writeValue, ct);
            }
            catch (Exception ex)
            {
                // Modbus 鍐欏け璐ヤ笉涓柇娴嬭瘯锛岃褰曞埌杩涘害鏂囨湰
                _currentLoadDesc = $"{step.Description}[写入失败:{ex.Message}]";
            }

            var stepDuration = TimeSpan.FromHours(step.DurationHours);
            var stepStart = DateTime.Now;
            SetState(TestSequenceState.Running, stepDuration.TotalSeconds);

            switch (config.Mode)
            {
                case TestMode.Velocity:
                    do
                    {
                        _velocityEngine!.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 1);
                        await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepStart, stepDuration,
                            () => _velocityEngine is { IsRunning: false });
                    } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                    break;

                case TestMode.Position:
                    do
                    {
                        _positionEngine!.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                            config.ProfileVelocity, config.AccelMs, config.DecelMs);
                        await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepStart, stepDuration,
                            () => _positionEngine is { IsRunning: false });
                    } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                    break;

                case TestMode.Torque:
                    await WaitForLoadStepBoundaryAsync(ct, config, step.StepIndex, stepStart, stepDuration);
                    break;
            }

            CompletedLoops = i + 1;
            StateChanged?.Invoke();
        }
    }

    private async Task WaitForLoadStepCycleCompleteAsync(
        CancellationToken ct,
        TestConfig config,
        int stepIndex,
        DateTime stepStart,
        TimeSpan stepDuration,
        Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - stepStart).TotalSeconds, stepDuration.TotalSeconds);
            StateChanged?.Invoke();

            if (CheckThresholds(stepIndex, config.Mode.ToString()))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(stepIndex, config.Mode.ToString(), _latestData, TotalElapsedS,
                    _currentLoadStep, _currentLoadDesc, _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
                _lastCollectUtc = nowUtc;
            }

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private async Task WaitForLoadStepBoundaryAsync(
        CancellationToken ct,
        TestConfig config,
        int stepIndex,
        DateTime stepStart,
        TimeSpan stepDuration)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - stepStart).TotalSeconds, stepDuration.TotalSeconds);
            StateChanged?.Invoke();

            if (CheckThresholds(stepIndex, config.Mode.ToString()))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(stepIndex, config.Mode.ToString(), _latestData, TotalElapsedS,
                    _currentLoadStep, _currentLoadDesc, _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
                _lastCollectUtc = nowUtc;
            }

            if (now - stepStart >= stepDuration)
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>閫熷害妯″紡锛氭鍙嶈浆寰幆锛屾瘡娆″惊鐜?= 涓€娆″畬鏁存鍙嶈浆鍛ㄦ湡</summary>
    private async Task RunVelocityModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;

        _velocityEngine = new VelocityCycleEngine(
            async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
            () => _latestData.ActualVelocity,
            _timings);

        _velocityEngine.StatusChanged += status => { };

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 1);
            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Velocity", modeStart, runDuration, () => _velocityEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
    }

    /// <summary>绛夊緟寰幆瀹屾垚锛堥€氱敤鏂规硶锛?/summary>
    private async Task WaitForCycleCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS,
        TestConfig config, string mode, DateTime modeStart, TimeSpan modeDuration, Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - modeStart).TotalSeconds, modeDuration.TotalSeconds);
            StateChanged?.Invoke();

            if (CheckThresholds(loop, mode))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, mode, _latestData, TotalElapsedS,
                    0, "",
                    _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
                _lastCollectUtc = nowUtc;
            }

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunPositionModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;

        _positionEngine = new PositionCycleEngine(
            async (pos, t) => await _motor.SetPositionAsync(pos, t),
            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
            () => _latestData.UserPosition,
            () => _latestData.ActualVelocity,
            _timings);

        _positionEngine.StatusChanged += status => { };

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Position", modeStart, runDuration, () => _positionEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunTorqueModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        await _motor.SetTorqueAsync(config.TargetTorque, ct);

        var interval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(interval);
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - modeStart).TotalSeconds, runDuration.TotalSeconds);
            StateChanged?.Invoke();

            if (_recorder.IsOpen)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(1, "Torque", _latestData, TotalElapsedS,
                    0, "",
                    _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
            }

            if (CheckThresholds(1, "Torque"))
                break;
            if (now - modeStart >= runDuration)
                break;
            await timer.WaitForNextTickAsync(ct);
        }
    }

    private static TimeSpan ResolveRunDuration(double runDurationHours)
    {
        if (double.IsNaN(runDurationHours) || double.IsInfinity(runDurationHours) || runDurationHours <= 0)
            runDurationHours = 0.001;
        return TimeSpan.FromHours(runDurationHours);
    }

    private async Task WaitForFirstRealtimeDataAsync(CancellationToken ct)
    {
        if (_hasRealtimeData)
            return;

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!_hasRealtimeData && DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            await Task.Delay(50, ct);
    }

    private async Task WriteDynamometerStepWithRetryAsync(byte slaveId, ushort register, ushort value, CancellationToken ct)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _dynamometerWriteGate.RunAsync(
                    innerCt => _modbus!.WriteRegisterAsync(
                        slaveId,
                        register,
                        value,
                        ModbusPriority.High,
                        innerCt),
                    ct);
                return;
            }
            catch (Exception ex) when (IsTransientModbusWriteError(ex) && attempt < maxAttempts)
            {
                lastError = ex;
                await Task.Delay(100 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        throw new InvalidOperationException(
            $"测功机写入失败(已重试{maxAttempts - 1}次): {lastError?.Message ?? "未知错误"}",
            lastError);
    }

    private static bool IsTransientModbusWriteError(Exception ex)
        => ex is TimeoutException or IOException or InvalidDataException;


    /// <summary>绛夊緟浣嶇疆杩愬姩瀹屾垚</summary>
    private async Task WaitForPositionCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS, TestConfig config)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (CheckThresholds(loop, "Position"))
                break;

            var now = DateTime.Now;
            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, "Position", _latestData, TotalElapsedS,
                    0, "",
                    _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
                _lastCollectUtc = nowUtc;
            }

            if (_positionEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private async Task PollPeripheralDataAsync(TestConfig config, CancellationToken ct)
    {
        if (_recordInternalEncoder && _sdo is not null)
            await TryUpdateInternalEncoderAsync(config.NodeId, ct);

        if (!config.ModbusEnabled || _modbus is null)
        {
            _latestModbusValues = null;
            _latestSensorTelemetry = null;
            return;
        }

        if (config.SensorEnabled)
        {
            if (_torqueTelemetryCache is not null
                && _torqueTelemetryCache.TryGetLatest(config.SensorSlaveId, out var cachedReading, out var sampledAtUtc)
                && DateTime.UtcNow - sampledAtUtc <= SensorTelemetryCacheMaxAge)
            {
                _latestSensorTelemetry = cachedReading;
            }
            else if (_torqueSensorReader is not null)
            {
                try
                {
                    _latestSensorTelemetry = await _torqueSensorReader.ReadAsync(config.SensorSlaveId, ModbusPriority.High, ct);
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
                    (ushort)config.ModbusRecordRegisters.Count, ModbusPriority.High, ct);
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

    private async Task TryUpdateInternalEncoderAsync(byte nodeId, CancellationToken ct)
    {
        if (nodeId == 0)
            return;

        try
        {
            var result = await _sdo!.ReadAsync(nodeId, new OdAddress(0x3008, 0), ct);
            if (result.Success && result.Data is { Length: >= 4 })
            {
                var value = BitConverter.ToInt32(result.Data, 0);
                _latestData = _latestData with { InternalEncoder = value };
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore read failures and keep last known value.
        }
    }

    private bool CheckThresholds(int loop, string phase)
    {
        if (_thresholdTriggered)
            return true;

        var alarm = _thresholdDetector.Detect(_latestData, _thresholdSettings);
        if (alarm is null)
            return false;

        TriggerAlarm(alarm, loop, phase);
        return true;
    }

    private void TriggerAlarm(ThresholdViolation alarm, int loop, string phase)
    {
        if (_thresholdTriggered)
            return;

        _thresholdTriggered = true;
        HasThresholdAlarm = true;
        LastAlarm = alarm;

        if (_recorder.IsOpen)
        {
            _recorder.Record(loop, phase, _latestData, TotalElapsedS,
                _currentLoadStep, _currentLoadDesc, _latestModbusValues, _latestSensorTelemetry,
                _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque, alarm.Remark);
            _recorder.Flush();
        }

        ThresholdExceeded?.Invoke(alarm);
        _cts?.Cancel();
    }

    private static bool TryMapDynamometerStep(
        IReadOnlyList<DynamometerTorquePoint> table,
        double targetTorqueNm,
        out ushort stepValue,
        out double mappedTorqueNm)
    {
        stepValue = 0;
        mappedTorqueNm = 0;
        if (table.Count == 0 || double.IsNaN(targetTorqueNm) || double.IsInfinity(targetTorqueNm))
            return false;

        var minTorqueNm = table.Min(p => p.TorqueNm);
        var maxTorqueNm = table.Max(p => p.TorqueNm);
        double lowerToleranceNm = 0;
        double upperToleranceNm = 0;
        if (table.Count >= 2)
        {
            var ordered = table.OrderBy(p => p.Step).ToList();
            var firstSpan = Math.Abs(ordered[1].TorqueNm - ordered[0].TorqueNm);
            var lastSpan = Math.Abs(ordered[^1].TorqueNm - ordered[^2].TorqueNm);
            lowerToleranceNm = firstSpan / 2.0;
            upperToleranceNm = lastSpan / 2.0;
        }

        if (targetTorqueNm < minTorqueNm - lowerToleranceNm || targetTorqueNm > maxTorqueNm + upperToleranceNm)
            return false;

        var nearest = table
            .OrderBy(p => Math.Abs(p.TorqueNm - targetTorqueNm))
            .ThenBy(p => p.Step)
            .First();

        stepValue = nearest.Step;
        mappedTorqueNm = nearest.TorqueNm;
        return true;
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
