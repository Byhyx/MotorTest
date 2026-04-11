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
    private readonly ISdoSnapshotStore _sdoSnapshotStore;
    private readonly ISdoTelemetryService _sdoTelemetryService;
    private readonly ITorqueTelemetryCache? _torqueTelemetryCache;
    private readonly ITorqueSensorReader? _torqueSensorReader;
    private readonly ProtocolTimings  _timings;
    private readonly RequestIntervalGate _dynamometerWriteGate = new(TimeSpan.FromMilliseconds(100));
    private readonly TestDataRecorder _recorder = new();
    private readonly ThresholdDetector _thresholdDetector = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;
    private DateTime _lastCollectUtc = DateTime.MinValue;

    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private int _startFlag; // 0=绌洪棽, 1=杩愯涓?

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;
    private TestMode? _activeLoadStepMode;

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
    private IDisposable? _telemetryLease;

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

    /// <summary>运行日志通知（后台线程触发，需自行 Dispatch 到 UI）</summary>
    public event Action<string>? LogMessage;

    public TestSequenceEngine(
        IMotorController motor,
        ProtocolTimings timings,
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetryService,
        IModbusClient? modbus = null,
        ITorqueTelemetryCache? torqueTelemetryCache = null,
        ITorqueSensorReader? torqueSensorReader = null)
    {
        _motor = motor;
        _timings = timings;
        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetryService = sdoTelemetryService;
        _modbus = modbus;
        _torqueTelemetryCache = torqueTelemetryCache;
        _torqueSensorReader = torqueSensorReader;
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
        _lastCollectUtc = DateTime.MinValue;
        _recordInternalEncoder = config.RecordFields.Count == 0
                                 || config.RecordFields.Contains("InternalEncoder", StringComparer.Ordinal);

        // 鍙湁璁剧疆浜嗚褰曟枃浠惰矾寰勬椂鎵嶆墦寮€璁板綍鍣?
        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
            _recorder.Open(config.RecordFilePath, config.Mode, config.RecordFields, null,
                config.ModbusEnabled, config.ModbusEnabled && config.SensorEnabled);

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop()
    {
        Log("收到停止请求。");
        _cts?.Cancel();
        _task?.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task RunAsync(TestConfig config, CancellationToken ct)
    {
        try
        {
            Log($"耐久测试开始：节点=0x{config.NodeId:X2}，模式={config.Mode}");
            if (config.NodeId == 0)
                throw new InvalidOperationException("NodeId 必须在 1~127 范围内。");
            _telemetryLease?.Dispose();
            _telemetryLease = _sdoTelemetryService.RegisterNode(config.NodeId, "TestSequenceEngine");

            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);

            // 纭繚鐢垫満宸蹭娇鑳?
            if (!await _motor.EnableAsync(ct))
            {
                Log("电机使能失败，测试未启动。");
                SetState(TestSequenceState.Idle, 0);
                return;
            }
            Log("电机上使能成功。");

            _runStartTime = DateTime.Now;

            var isLoadSequenceMode = config.ModbusEnabled
                                     && config.DynamometerEnabled
                                     && _modbus is not null
                                     && config.LoadSteps.Count > 0;

            if (!isLoadSequenceMode)
            {
                // 非负载序列：按全局模式初始化
                switch (config.Mode)
                {
                    case TestMode.Velocity:
                        Log("配置速度模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                        if (config.VelocityAccelMs > 0)
                            await _motor.SetVelocityAccelAsync(config.VelocityAccelMs, ct);
                        if (config.VelocityDecelMs > 0)
                            await _motor.SetVelocityDecelAsync(config.VelocityDecelMs, ct);
                        break;
                    case TestMode.Position:
                        Log("配置位置模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                        if (config.ProfileVelocity > 0)
                            await _motor.SetProfileVelocityAsync(config.ProfileVelocity, ct);
                        if (config.AccelMs > 0)
                            await _motor.SetProfileAccelAsync(config.AccelMs, ct);
                        if (config.DecelMs > 0)
                            await _motor.SetProfileDecelAsync(config.DecelMs, ct);
                        break;
                    case TestMode.Torque:
                        Log("配置力矩模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfileTorque, ct);
                        await _motor.SetTorqueMaxSpeedAsync(config.TorqueMaxSpeed, ct);
                        await _motor.SetTorqueRampAsync(config.TorqueRampMs, ct);
                        break;
                }
            }

            // 负载序列：按步骤模式执行
            if (isLoadSequenceMode)
            {
                Log($"进入负载序列模式，步骤数={config.LoadSteps.Count}。");
                await RunLoadSequenceAsync(config, ct);
            }
            else
            {
                switch (config.Mode)
                {
                    case TestMode.Velocity:
                        Log("进入速度模式执行。");
                        await RunVelocityModeAsync(config, ct);
                        break;
                    case TestMode.Position:
                        Log("进入位置模式执行。");
                        await RunPositionModeAsync(config, ct);
                        break;
                    case TestMode.Torque:
                        Log("进入力矩模式执行。");
                        await RunTorqueModeAsync(config, ct);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Log("测试任务已取消。");
        }
        catch (Exception ex)
        {
            Log($"测试异常终止：{ex.Message}");
        }
        finally
        {
            try { await _motor.StopAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log($"停止电机失败：{ex.Message}");
                System.Diagnostics.Debug.WriteLine($"TestSequenceEngine StopAsync failed: {ex}");
            }
            _velocityEngine?.Dispose();
            _velocityEngine = null;
            _positionEngine?.Dispose();
            _positionEngine = null;
            _telemetryLease?.Dispose();
            _telemetryLease = null;
            _recorder.Close();
            Log("测试结束，电机已停止。");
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
        _activeLoadStepMode = null;

        for (int i = 0; i < config.LoadSteps.Count && !ct.IsCancellationRequested; i++)
        {
            var step = config.LoadSteps[i];
            var stepMode = step.Mode ?? config.Mode;
            var stepModeText = stepMode.ToString();
            _currentLoadStep = step.StepIndex;
            _currentLoadDesc = step.Description;
            _currentSequenceTorqueSetting = step.TargetTorqueNm ?? step.Value;
            Log($"步骤 {step.StepIndex} 开始：模式={stepMode}，时长={step.DurationHours:F3}h，描述={step.Description}");

            // 鍐?Modbus 瀵勫瓨鍣ㄨ瀹氳礋杞?
            try
            {
                var stepSlaveId = step.SlaveId == 0 ? config.DynamometerSlaveId : step.SlaveId;
                var stepRegister = step.Register == 0 ? config.DynamometerTorqueRegister : step.Register;
                ushort writeValue = step.Value;
                Log($"步骤 {step.StepIndex}：准备写入负载，Slave={stepSlaveId} Register=0x{stepRegister:X4} 初始值={writeValue}");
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
                    Log($"步骤 {step.StepIndex}：目标扭矩 {targetTorqueNm:F3}Nm 映射为阶数 {writeValue}（表值 {mappedTorqueNm:F3}Nm）");
                }

                await WriteDynamometerStepWithRetryAsync(stepSlaveId, stepRegister, writeValue, ct);
                Log($"步骤 {step.StepIndex}：负载写入成功。");
            }
            catch (Exception ex)
            {
                // Modbus 鍐欏け璐ヤ笉涓柇娴嬭瘯锛岃褰曞埌杩涘害鏂囨湰
                _currentLoadDesc = $"{step.Description}[写入失败:{ex.Message}]";
                Log($"步骤 {step.StepIndex}：负载写入失败，继续执行。原因：{ex.Message}");
            }

            var stepDuration = TimeSpan.FromHours(step.DurationHours);
            var stepStart = DateTime.Now;
            SetState(TestSequenceState.Running, stepDuration.TotalSeconds);
            await ConfigureLoadStepModeAsync(config, step, stepMode, ct);

            switch (stepMode)
            {
                case TestMode.Velocity:
                {
                    var stepVelocityMotionMode = step.VelocityMotionMode ?? config.VelocityMotionMode;
                    var stepVelocityRpm = step.VelocityRpm ?? config.VelocityRpm;
                    var stepForwardMs = step.VelocityForwardMs ?? config.ForwardMs;
                    var stepReverseMs = step.VelocityReverseMs ?? config.ReverseMs;
                    var stepStopMs = step.VelocityStopMs ?? config.VelStopMs;

                    if (stepVelocityMotionMode == VelocityMotionMode.SingleDirection)
                    {
                        Log($"步骤 {step.StepIndex}：单方向速度运行，转速={stepVelocityRpm}rpm。");
                        await _motor.SetVelocityAsync(stepVelocityRpm, ct);
                        await WaitForLoadStepBoundaryAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration);
                    }
                    else
                    {
                        _velocityEngine ??= new VelocityCycleEngine(
                            async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
                            () => _latestData.ActualVelocity,
                            _timings);
                        var stepCycle = 0;

                        do
                        {
                            stepCycle++;
                            Log($"步骤 {step.StepIndex}：速度循环第 {stepCycle} 次开始。");
                            _velocityEngine!.Start(
                                stepVelocityRpm,
                                stepForwardMs,
                                stepReverseMs,
                                stepStopMs,
                                1,
                                stepVelocityMotionMode,
                                applyStopBeforeCompletion: true);
                            await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration,
                                () => _velocityEngine is { IsRunning: false });
                        } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                    }
                    break;
                }

                case TestMode.Position:
                {
                    var stepPositionA = step.PositionA ?? config.PositionA;
                    var stepPositionB = step.PositionB ?? config.PositionB;
                    var stepPositionWindow = step.PositionWindow ?? config.PositionWindow;
                    var stepProfileVelocity = step.ProfileVelocity ?? config.ProfileVelocity;
                    var stepAccelMs = step.AccelMs ?? config.AccelMs;
                    var stepDecelMs = step.DecelMs ?? config.DecelMs;

                    _positionEngine ??= new PositionCycleEngine(
                        async (pos, t) => await _motor.SetPositionAsync(pos, t),
                        async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
                        async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
                        async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
                        () => _latestData.UserPosition,
                        () => _latestData.ActualVelocity,
                        _timings);
                    var stepCycle = 0;

                    do
                    {
                        stepCycle++;
                        Log($"步骤 {step.StepIndex}：位置循环第 {stepCycle} 次开始。");
                        _positionEngine!.Start(stepPositionA, stepPositionB, stepPositionWindow, 1,
                            stepProfileVelocity, stepAccelMs, stepDecelMs);
                        await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration,
                            () => _positionEngine is { IsRunning: false });
                    } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                    break;
                }

                case TestMode.Torque:
                    Log($"步骤 {step.StepIndex}：力矩保持运行。");
                    await WaitForLoadStepBoundaryAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration);
                    break;
            }

            CompletedLoops = i + 1;
            StateChanged?.Invoke();
            Log($"步骤 {step.StepIndex} 完成。");
        }
    }

    private async Task ConfigureLoadStepModeAsync(TestConfig config, LoadSequenceStep step, TestMode stepMode, CancellationToken ct)
    {
        await EnsureLoadStepModeAsync(stepMode, ct);

        switch (stepMode)
        {
            case TestMode.Velocity:
            {
                var accel = step.VelocityAccelMs ?? config.VelocityAccelMs;
                var decel = step.VelocityDecelMs ?? config.VelocityDecelMs;
                if (accel > 0)
                    await _motor.SetVelocityAccelAsync(accel, ct);
                if (decel > 0)
                    await _motor.SetVelocityDecelAsync(decel, ct);
                Log($"步骤 {step.StepIndex}：速度参数已应用，加速={accel}ms，减速={decel}ms。");
                break;
            }
            case TestMode.Position:
            {
                var vel = step.ProfileVelocity ?? config.ProfileVelocity;
                var accel = step.AccelMs ?? config.AccelMs;
                var decel = step.DecelMs ?? config.DecelMs;
                if (vel > 0)
                    await _motor.SetProfileVelocityAsync(vel, ct);
                if (accel > 0)
                    await _motor.SetProfileAccelAsync(accel, ct);
                if (decel > 0)
                    await _motor.SetProfileDecelAsync(decel, ct);
                Log($"步骤 {step.StepIndex}：位置参数已应用，速度={vel}rpm，加速={accel}ms，减速={decel}ms。");
                break;
            }
            case TestMode.Torque:
            {
                var target = step.MotorTargetTorque ?? config.TargetTorque;
                var maxSpeed = step.MotorTorqueMaxSpeed ?? config.TorqueMaxSpeed;
                var rampMs = step.MotorTorqueRampMs ?? config.TorqueRampMs;
                await _motor.SetTorqueMaxSpeedAsync(maxSpeed, ct);
                await _motor.SetTorqueRampAsync(rampMs, ct);
                await _motor.SetTorqueAsync(target, ct);
                Log($"步骤 {step.StepIndex}：力矩参数已应用，目标={target}，最大速度={maxSpeed}rpm，斜坡={rampMs}ms。");
                break;
            }
        }
    }

    private async Task EnsureLoadStepModeAsync(TestMode stepMode, CancellationToken ct)
    {
        if (_activeLoadStepMode is null)
        {
            Log($"负载序列初次设置模式：{stepMode}。");
            if (!await _motor.SetModeAsync(MapToCia402Mode(stepMode), ct))
                throw new InvalidOperationException($"负载序列模式设置失败：设置到 {stepMode} 失败。");
            _activeLoadStepMode = stepMode;
            Log($"模式设置完成：{stepMode}。");
            return;
        }

        if (_activeLoadStepMode == stepMode)
        {
            Log($"模式保持不变：{stepMode}。");
            return;
        }

        Log($"模式切换：{_activeLoadStepMode} -> {stepMode}，执行流程：停机 -> 下使能 -> 切换模式 -> 上使能。");
        if (!await _motor.StopAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：停机失败。");
        Log("模式切换流程：停机成功。");
        if (!await _motor.DisableAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：下使能失败。");
        Log("模式切换流程：下使能成功。");
        if (!await _motor.SetModeAsync(MapToCia402Mode(stepMode), ct))
            throw new InvalidOperationException($"负载序列模式切换失败：切换到 {stepMode} 失败。");
        Log($"模式切换流程：已切换到 {stepMode}。");
        if (!await _motor.EnableAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：上使能失败。");
        Log("模式切换流程：上使能成功。");

        _velocityEngine?.Dispose();
        _velocityEngine = null;
        _positionEngine?.Dispose();
        _positionEngine = null;
        _activeLoadStepMode = stepMode;
        Log($"模式切换完成：当前模式={stepMode}。");
    }

    private static Cia402Mode MapToCia402Mode(TestMode mode)
        => mode switch
        {
            TestMode.Velocity => Cia402Mode.ProfileVelocity,
            TestMode.Position => Cia402Mode.ProfilePosition,
            TestMode.Torque => Cia402Mode.ProfileTorque,
            _ => Cia402Mode.ProfileVelocity,
        };

    private async Task WaitForLoadStepCycleCompleteAsync(
        CancellationToken ct,
        TestConfig config,
        int stepIndex,
        string phaseName,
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
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(stepIndex, phaseName))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(stepIndex, phaseName, _latestData, TotalElapsedS,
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
        string phaseName,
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
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(stepIndex, phaseName))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(stepIndex, phaseName, _latestData, TotalElapsedS,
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
        Log($"速度模式开始：方式={config.VelocityMotionMode}，目标转速={config.VelocityRpm}rpm，时长={runDuration.TotalHours:F3}h。");

        if (config.VelocityMotionMode == VelocityMotionMode.SingleDirection)
        {
            SetState(TestSequenceState.Running, runDuration.TotalSeconds);
            if (!await _motor.SetVelocityAsync(config.VelocityRpm, ct))
            {
                Log("速度模式下发单方向转速失败。");
                return;
            }
            Log($"单方向速度命令已下发：{config.VelocityRpm}rpm。");

            await WaitForCycleCompleteAsync(ct, 1, config.CollectionTimeS, config,
                "Velocity", modeStart, runDuration, () => DateTime.Now - modeStart >= runDuration);
            Log("速度模式（单方向）运行结束。");
            return;
        }

        _velocityEngine = new VelocityCycleEngine(
            async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
            () => _latestData.ActualVelocity,
            _timings);

        _velocityEngine.StatusChanged += status => Log($"[速度循环] {status}");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            Log($"速度模式循环第 {CompletedLoops + 1} 次开始。");
            _velocityEngine.Start(
                config.VelocityRpm,
                config.ForwardMs,
                config.ReverseMs,
                config.VelStopMs,
                1,
                config.VelocityMotionMode,
                applyStopBeforeCompletion: true);
            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Velocity", modeStart, runDuration, () => _velocityEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();
            Log($"速度模式循环第 {CompletedLoops} 次完成。");

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
        Log("速度模式运行结束。");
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
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(loop, mode))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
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
        Log($"位置模式开始：A={config.PositionA}，B={config.PositionB}，窗口={config.PositionWindow}，时长={runDuration.TotalHours:F3}h。");

        _positionEngine = new PositionCycleEngine(
            async (pos, t) => await _motor.SetPositionAsync(pos, t),
            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
            () => _latestData.UserPosition,
            () => _latestData.ActualVelocity,
            _timings);

        _positionEngine.StatusChanged += status => Log($"[位置循环] {status}");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            Log($"位置模式循环第 {CompletedLoops + 1} 次开始。");
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Position", modeStart, runDuration, () => _positionEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();
            Log($"位置模式循环第 {CompletedLoops} 次完成。");

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
        Log("位置模式运行结束。");
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunTorqueModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;
        Log($"力矩模式开始：目标={config.TargetTorque}，最大速度={config.TorqueMaxSpeed}rpm，斜坡={config.TorqueRampMs}ms，时长={runDuration.TotalHours:F3}h。");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        await _motor.SetTorqueAsync(config.TargetTorque, ct);
        Log("力矩命令已下发。");

        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - modeStart).TotalSeconds, runDuration.TotalSeconds);
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(1, "Torque"))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(1, "Torque", _latestData, TotalElapsedS,
                    0, "",
                    _latestModbusValues, _latestSensorTelemetry,
                    _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque);
                _lastCollectUtc = nowUtc;
            }

            if (now - modeStart >= runDuration)
                break;
            await timer.WaitForNextTickAsync(ct);
        }
        Log("力矩模式运行结束。");
    }

    private static TimeSpan ResolveRunDuration(double runDurationHours)
    {
        if (double.IsNaN(runDurationHours) || double.IsInfinity(runDurationHours) || runDurationHours <= 0)
            runDurationHours = 0.001;
        return TimeSpan.FromHours(runDurationHours);
    }

    private async Task WriteDynamometerStepWithRetryAsync(byte slaveId, ushort register, ushort value, CancellationToken ct)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                Log($"测功机写入尝试 {attempt}/{maxAttempts}：Slave={slaveId} Register=0x{register:X4} Value={value}");
                await _dynamometerWriteGate.RunAsync(
                    innerCt => _modbus!.WriteRegisterAsync(
                        slaveId,
                        register,
                        value,
                        ModbusPriority.High,
                        innerCt),
                    ct);
                Log("测功机写入成功。");
                return;
            }
            catch (Exception ex) when (IsTransientModbusWriteError(ex) && attempt < maxAttempts)
            {
                lastError = ex;
                Log($"测功机写入失败，准备重试：{ex.Message}");
                await Task.Delay(100 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                Log($"测功机写入失败，不再重试：{ex.Message}");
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
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(loop, "Position"))
                break;

            var nowUtc = DateTime.UtcNow;
            if (_recorder.IsOpen && nowUtc - _lastCollectUtc >= collectInterval)
            {
                await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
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

        _latestModbusValues = null;
    }

    private Task RefreshMotorTelemetryAsync(byte nodeId, bool includeSlowFields, CancellationToken ct)
    {
        if (nodeId == 0 || !_sdoSnapshotStore.TryGetLatest(nodeId, out var snapshot))
            return Task.CompletedTask;

        var source = snapshot.MotorData;
        var next = _latestData with
        {
            ActualVelocity = source.ActualVelocity,
            AbsolutePosition = source.AbsolutePosition,
            ActualTorque = source.ActualTorque,
            ActualCurrent = source.ActualCurrent,
            BusVoltage = source.BusVoltage,
            AlarmCode = source.AlarmCode,
            Encoder2Position = source.Encoder2Position,
            StatusWord = source.StatusWord,
            State = source.State,
            UserPosition = source.UserPosition,
            InternalEncoder = source.InternalEncoder
        };

        if (includeSlowFields)
        {
            next = next with
            {
                CoilTemperature = source.CoilTemperature,
                ModuleTemperature = source.ModuleTemperature,
                ActualMode = source.ActualMode
            };
        }

        if (!_recordInternalEncoder)
            next = next with { InternalEncoder = _latestData.InternalEncoder };

        _latestData = next with { Timestamp = DateTime.Now };
        return Task.CompletedTask;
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
        Log($"阈值触发：{alarm.Message}");
        _cts?.Cancel();
    }

    private void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        LogMessage?.Invoke($"{DateTime.Now:HH:mm:ss.fff}  {message}");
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
        _telemetryLease?.Dispose();
        _telemetryLease = null;
        _velocityEngine?.Dispose();
        _positionEngine?.Dispose();
        _recorder.Dispose();
    }
}
