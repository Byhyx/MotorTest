using MotorTester.Core.Abstractions;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Protocols;
using MotorTester.Core.Safety;

namespace MotorTester.Core.PowerCycle;

public enum PowerCycleState
{
    Idle, WaitingHeartbeat, ConfiguringTpdo, WaitingTpdoData,
    EnablingMotor, WaitingEnableConfirm,
    RunningVelocity, DisablingMotor, WaitingDisableConfirm,
    Recording, PoweringOff, WaitingPowerOff, PoweringOn,
    Completed, Error
}

public sealed class PowerCycleStepTimeoutException : TimeoutException
{
    public string StepName { get; }
    public TimeSpan Timeout { get; }

    public PowerCycleStepTimeoutException(string stepName, TimeSpan timeout)
        : base($"{stepName} 超时（{timeout.TotalSeconds:F0} 秒）")
    {
        StepName = stepName;
        Timeout = timeout;
    }
}

public class PowerCycleEngine : IDisposable
{
    private readonly IMotorControllerFactory _motorFactory;
    private readonly ICanOpenRouter          _router;
    private readonly IModbusClient           _modbus;
    private readonly ICanBus                 _canBus;
    private readonly ISdoSnapshotStore       _sdoSnapshotStore;
    private readonly ISdoTelemetryService    _sdoTelemetryService;
    private readonly RelayModuleExecutor     _relayExecutor = new();
    private readonly ThresholdDetector       _thresholdDetector = new();

    private PowerCycleConfig?        _config;
    private IMotorController?        _motor;
    private CancellationTokenSource? _cts;
    private MotorRealtimeData?       _latestData;
    private int                      _startFlag; // 0=绌洪棽, 1=杩愯涓?
    private int                      _currentLoopIndex;
    private bool                     _thresholdTriggered;
    private ThresholdViolation?      _lastThresholdViolation;
    private IDisposable?             _telemetryLease;

    // 内存快照：(使能后, 下使能后)
    private readonly List<MotorRealtimeData> _enableSnapshots  = [];
    private readonly List<MotorRealtimeData> _disableSnapshots = [];

    public PowerCycleState State          { get; private set; } = PowerCycleState.Idle;
    public int             CompletedLoops { get; private set; }
    public string          StatusMessage  { get; private set; } = "";

    public event Action?         StateChanged;
    public event Action<string>? LogMessage;
    public event Action<string>? TimeoutAborted;
    public event Action<ThresholdViolation>? ThresholdExceeded;
    public event Action<string, Dictionary<string, (double Max, double Min)>>? Completed;

    public PowerCycleEngine(
        IMotorControllerFactory motorFactory,
        ICanOpenRouter router,
        IModbusClient modbus,
        ICanBus canBus,
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetryService)
    {
        _motorFactory = motorFactory;
        _router       = router;
        _modbus       = modbus;
        _canBus       = canBus;
        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetryService = sdoTelemetryService;
    }

    public void Start(PowerCycleConfig config)
    {
        if (Interlocked.CompareExchange(ref _startFlag, 1, 0) != 0) return;
        _config        = config;
        CompletedLoops = 0;
        _enableSnapshots.Clear();
        _disableSnapshots.Clear();
        _currentLoopIndex = 0;
        _thresholdTriggered = false;
        _lastThresholdViolation = null;
        State          = PowerCycleState.Idle;
        _cts           = new CancellationTokenSource();
        _ = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void Stop() => _cts?.Cancel();

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var cfg = _config!;
        PowerCycleRecorder? recorder = null;
        if (!string.IsNullOrEmpty(cfg.RecordFilePath) && cfg.RecordFields.Count > 0)
            recorder = new PowerCycleRecorder(cfg.RecordFilePath, cfg.RecordFields, cfg.CompareFields);
        if (cfg.NodeId == 0)
            throw new InvalidOperationException("NodeId 必须在 1~127 范围内。");
        _telemetryLease?.Dispose();
        _telemetryLease = _sdoTelemetryService.RegisterNode(cfg.NodeId, "PowerCycleEngine");

        try
        {
            int maxLoops = cfg.LoopCount <= 0 ? int.MaxValue : cfg.LoopCount;

            for (int loop = 0; loop < maxLoops; loop++)
            {
                _currentLoopIndex = loop + 1;
                ct.ThrowIfCancellationRequested();

                // 1. 等待心跳并检查是否需要激活
                SetState(PowerCycleState.WaitingHeartbeat, $"第 {loop + 1} 次 — 等待节点 0x{cfg.NodeId:X2} 心跳...");
                var heartbeatData = await WaitWithTimeoutAsync(
                    token => WaitHeartbeatAsync(cfg.NodeId, token),
                    TimeSpan.FromSeconds(30),
                    "等待节点心跳",
                    ct);

                // 如果心跳数据全为0，发送激活指令并等待0x7F
                if (IsAllZero(heartbeatData))
                {
                    Log("检测到心跳全0，发送激活指令...");
                    _canBus.Send(new CanFrame(cfg.NodeId, new byte[] { 0x10, 0x10 }));
                    await Task.Delay(200, ct);
                    await WaitWithTimeoutAsync(
                        token => WaitHeartbeat7FAsync(cfg.NodeId, token),
                        TimeSpan.FromSeconds(30),
                        "等待激活后心跳 0x7F",
                        ct);
                    Log("激活成功，心跳 0x7F");
                }
                else
                {
                    Log("检测到心跳 0x7F");
                }

                // 2. 初始化控制器并建立 SDO 初始快照
                SetState(PowerCycleState.ConfiguringTpdo, "初始化 SDO 控制通道...");
                _motor = _motorFactory.Create(cfg.NodeId);
                _latestData = MotorRealtimeData.Empty;

                // 3. 等待第一帧 SDO 快照，确保后续阈值和记录基于 SDO 数据
                SetState(PowerCycleState.WaitingTpdoData, "等待 SDO 初始数据...");
                await WaitWithTimeoutAsync(
                    token => WaitFirstTelemetryAsync(cfg, token),
                    TimeSpan.FromSeconds(30),
                    "等待 SDO 初始数据",
                    ct);

                // 4. 使能
                SetState(PowerCycleState.EnablingMotor, "使能电机...");
                await _motor.EnableAsync(ct);

                // 5. 等待状态字为 OperationEnabled
                SetState(PowerCycleState.WaitingEnableConfirm, "等待使能确认...");
                await WaitWithTimeoutAsync(
                    token => WaitMotorStateAsync(cfg.NodeId, Cia402State.OperationEnabled, token),
                    TimeSpan.FromSeconds(30),
                    "等待使能确认",
                    ct);
                Log("使能成功");

                // 6. 使能后延时
                await Task.Delay(cfg.AfterEnableDelayMs, ct);

                // 7. 第一次快照（使能后）
                if (await RefreshTelemetrySnapshotAsync(cfg.NodeId, includeSlowFields: true, includeInternalEncoder: true, ct))
                {
                    var snapshot = await CloneMotorDataWithSdoAsync(cfg, ct);
                    _enableSnapshots.Add(snapshot);
                    if (recorder != null)
                        recorder.Record(loop + 1, snapshot, "使能后");
                }

                // 8. 运行（速度或位置模式）
                if (cfg.Mode == PowerCycleMode.Velocity)
                {
                    SetState(PowerCycleState.RunningVelocity, $"速度模式运行 {cfg.RunDurationMs} ms...");
                    await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                    await _motor.SetVelocityAccelAsync(cfg.VelocityAccelMs, ct);
                    await _motor.SetVelocityDecelAsync(cfg.VelocityDecelMs, ct);
                    await _motor.SetVelocityAsync(cfg.VelocityRpm, ct);
                    await WaitRunDurationAsync(cfg, cfg.RunDurationMs, ct);
                }
                else
                {
                    SetState(PowerCycleState.RunningVelocity, "位置模式运行...");
                    await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                    await _motor.SetProfileVelocityAsync(cfg.PositionVelocity, ct);
                    await _motor.SetProfileAccelAsync(cfg.PositionAccelMs, ct);
                    await _motor.SetProfileDecelAsync(cfg.PositionDecelMs, ct);

                    if (cfg.PositionType == PositionMoveType.Relative)
                    {
                        ushort cw1 = 0x6F, cw2 = 0x7F;
                        await _motor.WriteControlWordAsync(cw1, ct);
                        await _motor.SetPositionAsync(cfg.TargetPosition, ct);
                        await _motor.WriteControlWordAsync(cw2, ct);
                        await WaitWithTimeoutAsync(
                            token => WaitPositionReachedAsync(cfg.NodeId, cfg.TargetPosition, 0x3001, cfg.PositionWindow, token),
                            TimeSpan.FromSeconds(30),
                            "等待相对位置到位",
                            ct);
                    }
                    else
                    {
                        var positions = cfg.PositionList.Count > 0 ? cfg.PositionList : [cfg.TargetPosition];
                        int posIndex = loop % positions.Count;
                        int pos = positions[posIndex];

                        ushort cw1 = 0x2F, cw2 = 0x3F;
                        await _motor.WriteControlWordAsync(cw1, ct);
                        await _motor.SetPositionAsync(pos, ct);
                        await _motor.WriteControlWordAsync(cw2, ct);
                        await WaitWithTimeoutAsync(
                            token => WaitPositionReachedAsync(cfg.NodeId, pos, 0x6064, cfg.PositionWindow, token),
                            TimeSpan.FromSeconds(30),
                            "等待绝对位置到位",
                            ct);
                    }
                }

                // 9. 停止 + 下使能
                await _motor.StopAsync(ct);
                SetState(PowerCycleState.DisablingMotor, "下使能电机...");
                await _motor.DisableAsync(ct);

                // 10. 等待状态字为非使能（SwitchOnDisabled 或 ReadyToSwitchOn）
                SetState(PowerCycleState.WaitingDisableConfirm, "等待下使能确认...");
                await WaitWithTimeoutAsync(
                    token => WaitMotorDisabledAsync(cfg.NodeId, token),
                    TimeSpan.FromSeconds(30),
                    "等待下使能确认",
                    ct);
                Log("下使能成功");

                // 11. 下使能后延时
                await Task.Delay(cfg.AfterDisableDelayMs, ct);

                // 12. 第二次快照（下使能后）
                SetState(PowerCycleState.Recording, "记录数据快照...");
                if (await RefreshTelemetrySnapshotAsync(cfg.NodeId, includeSlowFields: true, includeInternalEncoder: true, ct))
                {
                    var snapshot = await CloneMotorDataWithSdoAsync(cfg, ct);
                    _disableSnapshots.Add(snapshot);
                    if (recorder != null)
                        recorder.Record(loop + 1, snapshot, "下使能后");
                }

                CleanupMotor();

                // 13. 断电
                var relayConfig = cfg.RelayModule.Normalize();
                SetState(PowerCycleState.PoweringOff, "执行继电器断电...");
                try
                {
                    await _relayExecutor.WriteOffAsync(_modbus, relayConfig, ModbusPriority.High, ct);
                    Log($"继电器断电完成: slave={relayConfig.SlaveId}, start=0x{relayConfig.StartRegister:X4}, quantity={relayConfig.Quantity}, value={relayConfig.OffValue}");
                }
                catch (Exception ex)
                {
                    Log($"继电器断电失败: {ex.Message}");
                    throw;
                }

                // 14. 断电等待
                SetState(PowerCycleState.WaitingPowerOff, $"断电等待 {relayConfig.OffDelayMs} ms...");
                await Task.Delay(relayConfig.OffDelayMs, ct);

                CompletedLoops = loop + 1;
                NotifyStateChanged();

                // 15. 上电
                SetState(PowerCycleState.PoweringOn, "执行继电器上电...");
                try
                {
                    await _relayExecutor.WriteOnAsync(_modbus, relayConfig, ModbusPriority.High, ct);
                    Log($"继电器上电完成: slave={relayConfig.SlaveId}, start=0x{relayConfig.StartRegister:X4}, quantity={relayConfig.Quantity}, value={relayConfig.OnValue}");
                }
                catch (Exception ex)
                {
                    Log($"继电器上电失败: {ex.Message}");
                    throw;
                }
            }

            SetState(PowerCycleState.Completed, $"测试完成，共 {CompletedLoops} 次循环");
            recorder?.Dispose();
            var diffs = cfg.CompareFields.Count > 0
                ? CalcDiff(cfg.CompareFields)
                : [];
            Completed?.Invoke(cfg.RecordFilePath, diffs);
        }
        catch (PowerCycleStepTimeoutException ex)
        {
            var message = $"等待超时：{ex.Message}，中止测试流程";
            Log(message);
            SetState(PowerCycleState.Error, message);
            TimeoutAborted?.Invoke(message);
            Completed?.Invoke("", []);
        }
        catch (OperationCanceledException)
        {
            if (_thresholdTriggered && _lastThresholdViolation is { } violation)
            {
                if (recorder != null && _latestData is { } data)
                {
                    recorder.Record(_currentLoopIndex <= 0 ? Math.Max(CompletedLoops, 1) : _currentLoopIndex,
                        data,
                        "阈值超限",
                        violation.Remark);
                    recorder.Flush();
                }

                var message = $"{violation.Message}，已停止测试流程";
                Log(message);
                SetState(PowerCycleState.Error, message);
                Completed?.Invoke(cfg.RecordFilePath, []);
            }
            else
            {
                Log("测试已停止");
                SetState(PowerCycleState.Idle, "已停止");
                recorder?.Dispose();
                var diffs = cfg.CompareFields.Count > 0 && _enableSnapshots.Count > 0 && _disableSnapshots.Count > 0
                    ? CalcDiff(cfg.CompareFields)
                    : [];
                Completed?.Invoke(cfg.RecordFilePath, diffs);
            }
        }
        catch (Exception ex)
        {
            Log($"测试异常: {ex.Message}");
            SetState(PowerCycleState.Error, $"错误: {ex.Message}");
            Completed?.Invoke("", []);
        }
        finally
        {
            recorder?.Dispose();
            CleanupMotor();
            _telemetryLease?.Dispose();
            _telemetryLease = null;
            Interlocked.Exchange(ref _startFlag, 0);
        }
    }

    // ── 等待心跳 0x7F ────────────────────────────────────────────────────────

    private async Task<byte[]> WaitHeartbeatAsync(byte nodeId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint cobId = (uint)(0x700 + nodeId);
        IDisposable? sub = null;
        try
        {
            sub = _router.Subscribe(cobId, frame =>
            {
                if (frame.Data.Length > 0)
                    tcs.TrySetResult(frame.Data);
            });
            using var _ = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task;
        }
        finally
        {
            sub?.Dispose();
        }
    }

    private async Task WaitHeartbeat7FAsync(byte nodeId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        uint cobId = (uint)(0x700 + nodeId);
        IDisposable? sub = null;
        try
        {
            sub = _router.Subscribe(cobId, frame =>
            {
                if (frame.Data.Length > 0 && frame.Data[0] == 0x7F)
                    tcs.TrySetResult();
            });
            using var _ = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task;
        }
        finally
        {
            sub?.Dispose();
        }
    }

    private static bool IsAllZero(byte[] data)
    {
        foreach (var b in data)
            if (b != 0) return false;
        return true;
    }

    // ── 等待 SDO 数据 ─────────────────────────────────────────────────────────

    private async Task WaitFirstTelemetryAsync(PowerCycleConfig cfg, CancellationToken ct)
    {
        var needInternalEncoder = cfg.RecordFields.Contains("InternalEncoder");
        while (!ct.IsCancellationRequested)
        {
            if (await RefreshTelemetrySnapshotAsync(cfg.NodeId, includeSlowFields: true, includeInternalEncoder: needInternalEncoder, ct))
                return;
            await Task.Delay(50, ct);
        }
    }

    // ── 等待电机状态 ──────────────────────────────────────────────────────────

    private async Task WaitMotorStateAsync(byte nodeId, Cia402State target, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await RefreshTelemetrySnapshotAsync(nodeId, includeSlowFields: false, includeInternalEncoder: false, ct);
            if (_latestData is { State: var state } && state == target)
                return;
            await Task.Delay(50, ct);
        }
    }

    private async Task WaitMotorDisabledAsync(byte nodeId, CancellationToken ct)
    {
        bool IsDisabled(Cia402State s) => s is Cia402State.SwitchOnDisabled or Cia402State.ReadyToSwitchOn or Cia402State.SwitchedOn;
        while (!ct.IsCancellationRequested)
        {
            await RefreshTelemetrySnapshotAsync(nodeId, includeSlowFields: false, includeInternalEncoder: false, ct);
            if (_latestData is { State: var state } && IsDisabled(state))
                return;
            await Task.Delay(50, ct);
        }
    }

    private async Task WaitPositionReachedAsync(byte nodeId, int targetPos, ushort objIndex, int window, CancellationToken ct)
    {
        bool loggedReadFailure = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshTelemetrySnapshotAsync(nodeId, includeSlowFields: false, includeInternalEncoder: false, ct);
                if (_latestData is { } data)
                {
                    loggedReadFailure = false;
                    int currentPos = objIndex == 0x3001 ? data.AbsolutePosition : data.UserPosition;
                    if (Math.Abs(currentPos - targetPos) <= window)
                        return;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (!loggedReadFailure)
                {
                    Log($"位置读取失败(Index=0x{objIndex:X4}): {ex.Message}");
                    loggedReadFailure = true;
                }
            }

            await Task.Delay(50, ct);
        }
    }

    private static async Task WaitWithTimeoutAsync(
        Func<CancellationToken, Task> action,
        TimeSpan timeout,
        string stepName,
        CancellationToken externalToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(timeout);

        try
        {
            await action(cts.Token);
        }
        catch (OperationCanceledException) when (!externalToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            throw new PowerCycleStepTimeoutException(stepName, timeout);
        }
    }

    private static async Task<T> WaitWithTimeoutAsync<T>(
        Func<CancellationToken, Task<T>> action,
        TimeSpan timeout,
        string stepName,
        CancellationToken externalToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(timeout);

        try
        {
            return await action(cts.Token);
        }
        catch (OperationCanceledException) when (!externalToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            throw new PowerCycleStepTimeoutException(stepName, timeout);
        }
    }

    // ── 辅助 ─────────────────────────────────────────────────────────────────

    private async Task WaitRunDurationAsync(PowerCycleConfig cfg, int durationMs, CancellationToken ct)
    {
        var intervalMs = Math.Clamp(cfg.TpdoSnapshotDelayMs <= 0 ? 100 : cfg.TpdoSnapshotDelayMs, 20, 500);
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, durationMs));
        while (!ct.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            await RefreshTelemetrySnapshotAsync(cfg.NodeId, includeSlowFields: false, includeInternalEncoder: false, ct);
            var remainingMs = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
            if (remainingMs <= 0)
                break;
            await Task.Delay(Math.Min(intervalMs, remainingMs), ct);
        }
    }

    private Task<bool> RefreshTelemetrySnapshotAsync(
        byte nodeId,
        bool includeSlowFields,
        bool includeInternalEncoder,
        CancellationToken ct)
    {
        if (nodeId == 0 || !_sdoSnapshotStore.TryGetLatest(nodeId, out var snapshot))
            return Task.FromResult(false);

        var source = snapshot.MotorData;
        var next = (_latestData ?? MotorRealtimeData.Empty) with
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
            UserPosition = source.UserPosition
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

        if (includeInternalEncoder)
            next = next with { InternalEncoder = source.InternalEncoder };

        if (_thresholdTriggered || _config is null)
        {
            _latestData = next with { Timestamp = DateTime.Now };
            return Task.FromResult(true);
        }

        next = next with { Timestamp = DateTime.Now };
        _latestData = next;
        TryTriggerThreshold(next);
        return Task.FromResult(true);
    }

    private void CleanupMotor()
    {
        if (_motor is null) return;
        (_motor as IDisposable)?.Dispose();
        _motor = null;
    }

    private void SetState(PowerCycleState state, string msg)
    {
        State = state; StatusMessage = msg;
        Log(msg); NotifyStateChanged();
    }

    private void Log(string msg) => LogMessage?.Invoke($"{DateTime.Now:HH:mm:ss.fff}  {msg}");
    private void NotifyStateChanged() => StateChanged?.Invoke();

    /// <summary>基于最新 SDO 快照复制一份记录数据。</summary>
    private async Task<MotorRealtimeData> CloneMotorDataWithSdoAsync(PowerCycleConfig cfg, CancellationToken ct)
    {
        var needInternalEncoder = cfg.RecordFields.Contains("InternalEncoder");
        await RefreshTelemetrySnapshotAsync(cfg.NodeId, includeSlowFields: true, includeInternalEncoder: needInternalEncoder, ct);
        return _latestData ?? MotorRealtimeData.Empty;
    }

    internal static bool TryReadInt32(SdoResult? result, out int value)
    {
        value = 0;
        if (result is null || !result.Success || result.Data is null || result.Data.Length < 4)
            return false;

        value = BitConverter.ToInt32(result.Data, 0);
        return true;
    }

    private void TryTriggerThreshold(MotorRealtimeData data)
    {
        if (_thresholdTriggered || _config is null)
            return;

        var violation = _thresholdDetector.Detect(data, _config.Thresholds);
        if (violation is null)
            return;

        _thresholdTriggered = true;
        _lastThresholdViolation = violation;
        ThresholdExceeded?.Invoke(violation);
        _cts?.Cancel();
    }

    /// <summary>计算差值：enableSnapshots[i] - disableSnapshots[i-1]，返回每个字段的(最大,最小)</summary>
    private Dictionary<string, (double Max, double Min)> CalcDiff(List<string> fields)
    {
        var result = new Dictionary<string, (double Max, double Min)>();
        int pairCount = Math.Min(_enableSnapshots.Count, _disableSnapshots.Count);
        if (pairCount == 0) return result;

        foreach (var field in fields)
        {
            var diffs = new List<double>();
            for (int i = 1; i < pairCount; i++)
            {
                double en = GetFieldValue(_enableSnapshots[i], field);
                double dis = GetFieldValue(_disableSnapshots[i - 1], field);
                diffs.Add(en - dis);
            }
            if (diffs.Count > 0)
                result[field] = (diffs.Max(), diffs.Min());
        }
        return result;
    }

    private static double GetFieldValue(MotorRealtimeData data, string field) => field switch
    {
        "ActualVelocity"    => data.ActualVelocity,
        "AbsolutePosition"  => data.AbsolutePosition,
        "ActualTorque"     => data.ActualTorque,
        "ActualCurrent"    => data.ActualCurrent,
        "BusVoltage"       => data.BusVoltage,
        "AlarmCode"        => data.AlarmCode,
        "CoilTemperature"  => data.CoilTemperature,
        "ModuleTemperature" => data.ModuleTemperature,
        "Encoder2Position" => data.Encoder2Position,
        "ActualMode"       => data.ActualMode,
        "UserPosition"     => data.UserPosition,
        "InternalEncoder"  => data.InternalEncoder,
        _                  => 0
    };

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _telemetryLease?.Dispose();
        _telemetryLease = null;
        CleanupMotor();
    }
}

