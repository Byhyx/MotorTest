using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.PowerCycle;

public enum PowerCycleState
{
    Idle, WaitingHeartbeat, ConfiguringTpdo, WaitingTpdoData,
    EnablingMotor, WaitingEnableConfirm,
    RunningVelocity, DisablingMotor, WaitingDisableConfirm,
    Recording, PoweringOff, WaitingPowerOff, PoweringOn,
    Completed, Error
}

public class PowerCycleEngine : IDisposable
{
    private readonly IMotorControllerFactory _motorFactory;
    private readonly ICanOpenRouter          _router;
    private readonly IModbusClient           _modbus;

    private PowerCycleConfig?        _config;
    private IMotorController?        _motor;
    private CancellationTokenSource? _cts;
    private MotorRealtimeData?       _latestData;
    private bool                     _tpdoReceived;

    // 内存快照：(使能后, 下使能后)
    private readonly List<MotorRealtimeData> _enableSnapshots  = [];
    private readonly List<MotorRealtimeData> _disableSnapshots = [];

    public PowerCycleState State          { get; private set; } = PowerCycleState.Idle;
    public int             CompletedLoops { get; private set; }
    public string          StatusMessage  { get; private set; } = "";

    public event Action?         StateChanged;
    public event Action<string>? LogMessage;
    public event Action<string, Dictionary<string, (double Max, double Min)>>? Completed;

    public PowerCycleEngine(IMotorControllerFactory motorFactory, ICanOpenRouter router, IModbusClient modbus)
    {
        _motorFactory = motorFactory;
        _router       = router;
        _modbus       = modbus;
    }

    public void Start(PowerCycleConfig config)
    {
        if (State != PowerCycleState.Idle) return;
        _config        = config;
        CompletedLoops = 0;
        _enableSnapshots.Clear();
        _disableSnapshots.Clear();
        _cts           = new CancellationTokenSource();
        _ = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void Stop() => _cts?.Cancel();

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var cfg = _config!;
        PowerCycleRecorder? recorder = null;
        if (!string.IsNullOrEmpty(cfg.RecordFilePath) && cfg.RecordFields.Count > 0)
            recorder = new PowerCycleRecorder(cfg.RecordFilePath, cfg.RecordFields);

        try
        {
            int maxLoops = cfg.LoopCount <= 0 ? int.MaxValue : cfg.LoopCount;

            for (int loop = 0; loop < maxLoops; loop++)
            {
                ct.ThrowIfCancellationRequested();

                // 1. 等待心跳 0x7F (PreOperational)
                SetState(PowerCycleState.WaitingHeartbeat, $"第 {loop + 1} 次 — 等待节点 0x{cfg.NodeId:X2} 心跳(0x7F)...");
                await WaitHeartbeatAsync(cfg.NodeId, ct);

                // 2. 配置 TPDO
                SetState(PowerCycleState.ConfiguringTpdo, "配置 TPDO...");
                _motor = _motorFactory.Create(cfg.NodeId);
                _tpdoReceived = false;
                _latestData   = null;
                _motor.DataUpdated += OnDataUpdated;

                if (!await _motor.ConfigureTpdoAsync(ct))
                {
                    Log("TPDO 配置失败，跳过本次循环");
                    CleanupMotor();
                    continue;
                }

                // 3. 等待第一次 TPDO 数据
                SetState(PowerCycleState.WaitingTpdoData, "等待 TPDO 数据...");
                await WaitTpdoDataAsync(ct);

                // 4. 使能
                SetState(PowerCycleState.EnablingMotor, "使能电机...");
                await _motor.EnableAsync(ct);

                // 5. 等待状态字为 OperationEnabled
                SetState(PowerCycleState.WaitingEnableConfirm, "等待使能确认...");
                await WaitMotorStateAsync(Cia402State.OperationEnabled, ct);
                Log("使能成功");

                // 6. 使能后延时
                await Task.Delay(cfg.AfterEnableDelayMs, ct);

                // 7. 第一次快照（使能后）
                if (_latestData is { } enableData)
                {
                    var snapshot = CloneMotorData(enableData);
                    _enableSnapshots.Add(snapshot);
                    if (recorder != null)
                        recorder.Record(loop + 1, snapshot, "使能后");
                }

                // 8. 切速度模式 + 设参数 + 运行
                SetState(PowerCycleState.RunningVelocity, $"速度模式运行 {cfg.RunDurationMs} ms...");
                await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                await _motor.SetVelocityAccelAsync(cfg.VelocityAccelMs, ct);
                await _motor.SetVelocityDecelAsync(cfg.VelocityDecelMs, ct);
                await _motor.SetVelocityAsync(cfg.VelocityRpm, ct);
                await Task.Delay(cfg.RunDurationMs, ct);

                // 9. 停止 + 下使能
                await _motor.StopAsync(ct);
                SetState(PowerCycleState.DisablingMotor, "下使能电机...");
                await _motor.DisableAsync(ct);

                // 10. 等待状态字为非使能（SwitchOnDisabled 或 ReadyToSwitchOn）
                SetState(PowerCycleState.WaitingDisableConfirm, "等待下使能确认...");
                await WaitMotorDisabledAsync(ct);
                Log("下使能成功");

                // 11. 下使能后延时
                await Task.Delay(cfg.AfterDisableDelayMs, ct);

                // 12. 第二次快照（下使能后）
                SetState(PowerCycleState.Recording, "记录数据快照...");
                if (_latestData is { } disableData)
                {
                    var snapshot = CloneMotorData(disableData);
                    _disableSnapshots.Add(snapshot);
                    if (recorder != null)
                        recorder.Record(loop + 1, snapshot, "下使能后");
                }

                CleanupMotor();

                // 13. 断电
                SetState(PowerCycleState.PoweringOff, "发送断电指令...");
                if (cfg.PowerOffCommand.Length > 0)
                    await _modbus.SendRawAsync(cfg.PowerOffCommand, ct);
                Log("断电指令已发送");

                // 14. 断电等待
                SetState(PowerCycleState.WaitingPowerOff, $"断电等待 {cfg.PowerOffDelayS} 秒...");
                await Task.Delay(cfg.PowerOffDelayS * 1000, ct);

                CompletedLoops = loop + 1;
                NotifyStateChanged();

                // 15. 上电
                SetState(PowerCycleState.PoweringOn, "发送上电指令...");
                if (cfg.PowerOnCommand.Length > 0)
                    await _modbus.SendRawAsync(cfg.PowerOnCommand, ct);
                Log("上电指令已发送");
            }

            SetState(PowerCycleState.Completed, $"测试完成，共 {CompletedLoops} 次循环");
            recorder?.Dispose();
            recorder = null;
            var diffs = cfg.CompareFields.Count > 0
                ? CalcDiff(cfg.CompareFields)
                : [];
            Completed?.Invoke(cfg.RecordFilePath, diffs);
        }
        catch (OperationCanceledException)
        {
            Log("测试已停止");
            SetState(PowerCycleState.Idle, "已停止");
            Completed?.Invoke("", []);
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
        }
    }

    // ── 等待心跳 0x7F ────────────────────────────────────────────────────────

    private Task WaitHeartbeatAsync(byte nodeId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        uint cobId = (uint)(0x700 + nodeId);
        IDisposable? sub = null;
        sub = _router.Subscribe(cobId, frame =>
        {
            if (frame.Data.Length < 1 || frame.Data[0] != 0x7F) return;
            sub?.Dispose();
            tcs.TrySetResult();
        });
        ct.Register(() => { sub?.Dispose(); tcs.TrySetCanceled(ct); });
        return tcs.Task;
    }

    // ── 等待 TPDO 数据 ────────────────────────────────────────────────────────

    private Task WaitTpdoDataAsync(CancellationToken ct)
    {
        if (_tpdoReceived) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested && !_tpdoReceived)
                await Task.Delay(50, ct);
            if (ct.IsCancellationRequested) tcs.TrySetCanceled(ct);
            else tcs.TrySetResult();
        }, ct);
        return tcs.Task;
    }

    // ── 等待电机状态 ──────────────────────────────────────────────────────────

    private Task WaitMotorStateAsync(Cia402State target, CancellationToken ct)
    {
        if (_motor?.State == target) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var motor = _motor!;
        void Handler(Cia402State s) { if (s == target) { motor.StateChanged -= Handler; tcs.TrySetResult(); } }
        motor.StateChanged += Handler;
        ct.Register(() => { motor.StateChanged -= Handler; tcs.TrySetCanceled(ct); });
        if (motor.State == target) { motor.StateChanged -= Handler; tcs.TrySetResult(); }
        return tcs.Task;
    }

    private Task WaitMotorDisabledAsync(CancellationToken ct)
    {
        bool IsDisabled(Cia402State s) => s is Cia402State.SwitchOnDisabled or Cia402State.ReadyToSwitchOn or Cia402State.SwitchedOn;
        if (_motor is not null && IsDisabled(_motor.State)) return Task.CompletedTask;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var motor = _motor!;
        void Handler(Cia402State s) { if (IsDisabled(s)) { motor.StateChanged -= Handler; tcs.TrySetResult(); } }
        motor.StateChanged += Handler;
        ct.Register(() => { motor.StateChanged -= Handler; tcs.TrySetCanceled(ct); });
        return tcs.Task;
    }

    // ── 辅助 ─────────────────────────────────────────────────────────────────

    private void OnDataUpdated(MotorRealtimeData data) { _latestData = data; _tpdoReceived = true; }

    private void CleanupMotor()
    {
        if (_motor is null) return;
        _motor.DataUpdated -= OnDataUpdated;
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

    /// <summary>复制电机实时数据</summary>
    private static MotorRealtimeData CloneMotorData(MotorRealtimeData src) => new()
    {
        ActualVelocity    = src.ActualVelocity,
        AbsolutePosition  = src.AbsolutePosition,
        ActualTorque     = src.ActualTorque,
        ActualCurrent    = src.ActualCurrent,
        BusVoltage       = src.BusVoltage,
        AlarmCode        = src.AlarmCode,
        CoilTemperature  = src.CoilTemperature,
        ModuleTemperature = src.ModuleTemperature,
        Encoder2Position = src.Encoder2Position,
        ActualMode       = src.ActualMode,
        UserPosition     = src.UserPosition,
    };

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
        _                  => 0
    };

    public void Dispose() { _cts?.Cancel(); _cts?.Dispose(); CleanupMotor(); }
}
