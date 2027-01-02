using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class MotorControlViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly IUiDispatcher _dispatcher;
    private readonly INodeCommandBroker _broker;
    private readonly ISdoClient _sdo;
    private readonly ISdoSnapshotStore _sdoSnapshotStore;
    private readonly ISdoTelemetryService _sdoTelemetry;
    private readonly INmtService _nmt;
    private readonly ProtocolTimings _timings;
    private const string ZeroOperationPassword = "22222777";
    private static bool _zeroPasswordVerifiedInSession;
    public TorqueSensorRealtimeMonitor TorqueSensorMonitor { get; }
    private IMotorController? _motor;
    private SdoRealtimeMonitor? _sdoMonitor;
    private MotorRealtimeData _controlData = MotorRealtimeData.Empty;
    private bool _hasRealtimeData;

    /// <summary>是否已收到过实时数据（用于区分 0x6064 默认值 0 与真实数据）</summary>
    public bool HasRealtimeData => _hasRealtimeData;
    // 实时位置/速度：优先来自 TPDO，无 TPDO 时回退 SDO 快照，供往复引擎无撕裂读取
    private int   _liveUserPosition;
    private short _liveActualVelocity;
    private long  _lastTpdoTicks;
    private long  _lastDisplayTicks;
    private byte _nodeId = 1;
    private bool _firmwareVersionRead;
    private bool _firmwareVersionReadInProgress;
    private bool _sdoRealtimeMonitorEnabled = true;

    // ── 节点配置 ────────────────────────────────────────────
    [ObservableProperty] private string _nodeIdInput  = "";
    [ObservableProperty] private string _activeNodeId = "未连接";

    // ── NMT 状态 ─────────────────────────────────────────────
    [ObservableProperty] private string _nmtStateText = "未知";
    [ObservableProperty] private string _nmtStateColor = "#888888";

    // ── CIA402 状态 ──────────────────────────────────────────
    [ObservableProperty] private string _stateText     = "Unknown";
    [ObservableProperty] private string _stateColor    = "#888888";
    [ObservableProperty] private string _statusWordText = "0x0000";

    // ── TPDO1：速度 / 绝对位置 / 转矩 ───────────────────────
    [ObservableProperty] private short _actualVelocity;
    [ObservableProperty] private int   _absolutePosition;
    [ObservableProperty] private short _actualTorque;

    // ── TPDO2：电流 / 母线电压 / 报警码 ─────────────────────
    [ObservableProperty] private string _actualCurrentText = "0.0";
    [ObservableProperty] private ushort _busVoltage;
    [ObservableProperty] private string _alarmCodeText = "无";
    [ObservableProperty] private string _alarmCodeDesc = "";

    // ── TPDO3：温度 / 第二编码器 ─────────────────────────────
    [ObservableProperty] private ushort _coilTemperature;
    [ObservableProperty] private ushort _moduleTemperature;
    [ObservableProperty] private uint   _encoder2Position;
    [ObservableProperty] private int    _internalEncoder;

    // ── TPDO4：模式显示 / 用户位置 ──────────────────────────
    [ObservableProperty] private string _actualModeText = "-";
    [ObservableProperty] private int    _userPosition;

    // ── 固件版本 ─────────────────────────────────────────────
    [ObservableProperty] private string _firmwareVersion = "";

    // ── 控制输入：操作模式（由各操作按钮自动切换） ───────────
    private async Task<bool> EnsureModeAsync(Cia402Mode mode)
    {
        if (_motor is null) return false;
        if (_controlData.ActualMode == (sbyte)mode)
            return true;

        bool wasEnabled = (_controlData.StatusWord & 0x6F) == 0x27;
        if (wasEnabled)
            await _motor.DisableAsync();

        bool ok = await _motor.SetModeAsync(mode);
        if (!ok)
        {
            AppendLog($"切换模式失败: {ModeDisplayName(mode)}");
            return false;
        }

        if (wasEnabled && !await _motor.EnableAsync())
        {
            AppendLog($"切换模式后恢复使能失败: {ModeDisplayName(mode)}");
            return false;
        }

        AppendLog($"已自动切换模式: {ModeDisplayName(mode)}");
        return true;
    }

    private static string ModeDisplayName(Cia402Mode mode) => mode switch
    {
        Cia402Mode.Homing          => "回零模式",
        Cia402Mode.ProfileVelocity => "速度模式",
        Cia402Mode.ProfilePosition => "位置模式",
        Cia402Mode.ProfileTorque   => "转矩模式",
        _                          => mode.ToString()
    };

    // ── 控制输入：速度模式（公共参数） ──────────────────────
    [ObservableProperty] private string _targetVelocity  = "";
    [ObservableProperty] private string _velAccelMs      = "";
    [ObservableProperty] private string _velDecelMs      = "";

    // ── 速度子模式：Direct / Jog / Cycle ────────────────────
    public enum VelSubModeEnum { Direct, Jog, Cycle }
    [ObservableProperty] private VelSubModeEnum _velSubMode = VelSubModeEnum.Jog;

    // ── 控制输入：速度正反转循环 ─────────────────────────────
    [ObservableProperty] private string _velCycleForwardMs = "";
    [ObservableProperty] private string _velCycleReverseMs = "";
    [ObservableProperty] private string _velCycleStopMs    = "";
    [ObservableProperty] private string _velCycleLoops     = "";
    [ObservableProperty] private bool   _isVelCycleRunning;
    private VelocityCycleEngine? _velCycleEngine;
    private IDisposable? _velCycleLease;

    // ── 控制输入：位置往复模式 ───────────────────────────────
    [ObservableProperty] private string _positionA           = "";
    [ObservableProperty] private string _positionB           = "";
    [ObservableProperty] private string _positionWindow      = "";
    [ObservableProperty] private string _loopCount           = "";
    [ObservableProperty] private string _cycleProfileVelocity = "";
    [ObservableProperty] private string _cycleAccelMs        = "";
    [ObservableProperty] private string _cycleDecelMs        = "";
    [ObservableProperty] private string _cycleDwellMs        = "";
    [ObservableProperty] private bool   _isCycleRunning;
    [ObservableProperty] private string _positionCycleStatusText = "就绪";
    private PositionCycleEngine? _cycleEngine;
    private IDisposable? _positionCycleLease;

    // ── 控制输入：回零模式 ───────────────────────────────────
    [ObservableProperty] private string _homingParam2034 = "";
    [ObservableProperty] private string _homingTimeout = "";
    [ObservableProperty] private bool _isHomingBlocking;
    private CancellationTokenSource? _homingCts;

    // ── 控制输入：力矩模式 ───────────────────────────────────
    [ObservableProperty] private string _targetTorque = "";
    [ObservableProperty] private string _maxSpeedRpm  = "";
    [ObservableProperty] private string _accelMs      = "";

    // ── 操作日志 ────────────────────────────────────────────
    [ObservableProperty] private string _log = "";
    [ObservableProperty] private bool _isRecordingOperationLog;
    [ObservableProperty] private string _operationLogFilePath = "";
    private LogFileRecorder? _logRecorder;

    partial void OnIsRecordingOperationLogChanged(bool value)
    {
        if (value)
        {
            if (_logRecorder is not null)
                return;
            _logRecorder = new LogFileRecorder("操作日志", _nodeId, DateTime.Now);
            _logRecorder.FileChanged += OnOperationLogFileChanged;
            _logRecorder.SetBaseline(Log);
            OnOperationLogFileChanged(_logRecorder.Start());
        }
        else
        {
            StopLogRecorder();
        }
    }

    partial void OnLogChanged(string value) => _logRecorder?.WriteDelta(value);

    private void OnOperationLogFileChanged(string path) => OperationLogFilePath = path;

    private void StopLogRecorder()
    {
        if (_logRecorder is null)
            return;
        _logRecorder.FileChanged -= OnOperationLogFileChanged;
        _logRecorder.Dispose();
        _logRecorder = null;
        OperationLogFilePath = string.Empty;
    }

    public MotorControlViewModel(
        IMotorControllerFactory factory,
        IUiDispatcher dispatcher,
        INodeCommandBroker broker,
        ISdoClient sdo,
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetry,
        ISettingsService settings,
        INmtService nmt,
        ProtocolTimings timings,
        TorqueSensorRealtimeMonitor torqueSensorMonitor)
    {
        _factory    = factory;
        _dispatcher = dispatcher;
        _broker     = broker;
        _sdo        = sdo;
        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetry = sdoTelemetry;
        _nmt        = nmt;
        _timings    = timings;
        TorqueSensorMonitor = torqueSensorMonitor;

        var cfg = settings.Current;
        NodeIdInput = cfg.Protocol.DefaultNodeId.ToString();
        TargetVelocity = cfg.MotorControl.TargetVelocity.ToString();
        VelAccelMs = cfg.MotorControl.VelAccelMs.ToString();
        VelDecelMs = cfg.MotorControl.VelDecelMs.ToString();
        VelCycleForwardMs = cfg.MotorControl.VelCycleForwardMs.ToString();
        VelCycleReverseMs = cfg.MotorControl.VelCycleReverseMs.ToString();
        VelCycleStopMs = cfg.MotorControl.VelCycleStopMs.ToString();
        VelCycleLoops = cfg.MotorControl.VelCycleLoops.ToString();
        PositionA = cfg.MotorControl.PositionA.ToString();
        PositionB = cfg.MotorControl.PositionB.ToString();
        PositionWindow = cfg.MotorControl.PositionWindow.ToString();
        LoopCount = cfg.MotorControl.LoopCount.ToString();
        CycleProfileVelocity = cfg.MotorControl.ProfileVelocity.ToString();
        CycleAccelMs = cfg.MotorControl.CycleAccelMs.ToString();
        CycleDecelMs = cfg.MotorControl.CycleDecelMs.ToString();
        CycleDwellMs = cfg.MotorControl.DwellMs.ToString();
        HomingParam2034 = cfg.MotorControl.HomingParam2034.ToString();
        HomingTimeout = cfg.MotorControl.HomingTimeout.ToString();
        TargetTorque = cfg.MotorControl.TargetTorque.ToString();
        MaxSpeedRpm = cfg.MotorControl.MaxSpeedRpm.ToString();
        AccelMs = cfg.MotorControl.TorqueAccelMs.ToString();

        ApplyNodeId();
    }

    // ── 节点切换 ────────────────────────────────────────────

    public bool IsZeroPasswordVerifiedInSession => _zeroPasswordVerifiedInSession;

    public async Task ZeroBySdoWithPasswordAsync(string password)
    {
        if (!_zeroPasswordVerifiedInSession &&
            !string.Equals(password, ZeroOperationPassword, StringComparison.Ordinal))
        {
            AppendLog("密码错误，已取消找零");
            return;
        }

        _zeroPasswordVerifiedInSession = true;

        if (!TryAcquireWrite("MotorControl.ZeroBySdo", out var writeLease))
            return;

        using var _ = writeLease;
        AppendLog("正在执行找零...");
        try
        {
            if (_motor is null) { AppendLog("电机控制器未初始化"); return; }
            if (!await EnsureModeAsync(Cia402Mode.Homing))
                return;

            var addr = new OdAddress(0x4000, 0x00);
            var result = await _sdo.WriteAsync(_nodeId, addr, [0x01]);

            if (!result.Success)
                result = await _sdo.WriteAsync(_nodeId, addr, BitConverter.GetBytes(1u));

            AppendLog(result.Success
                ? "找零命令已发送"
                : $"找零失败: Abort=0x{(uint)result.AbortCode:X8}");
        }
        catch (Exception ex)
        {
            AppendLog($"找零异常: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ApplyNodeId()
    {
        byte nodeId;
        var input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out nodeId)
            : byte.TryParse(input, out nodeId);

        if (!ok || nodeId == 0) { AppendLog("节点 ID 无效（范围 1~127）"); return; }
        SetNodeId(nodeId);
    }

    /// <summary>由外部（MainViewModel）统一设置节点 ID</summary>
    public void SetNodeId(byte nodeId)
    {
        _nodeId = nodeId;
        NodeIdInput = nodeId.ToString();
        _velCycleEngine?.Stop();
        _cycleEngine?.Stop();
        IsVelCycleRunning = false;
        IsCycleRunning = false;
        ReleaseCycleLeases();

        if (_motor is not null)
        {
            _motor.StateChanged -= OnStateChanged;
            _motor.DataUpdated -= OnMotorDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }
        if (_sdoMonitor is not null)
        {
            _sdoMonitor.DataUpdated -= OnMonitorDataUpdated;
            _sdoMonitor.Dispose();
            _sdoMonitor = null;
        }
        _nmt.NodeStateChanged -= OnNmtStateChanged;

        _lastTpdoTicks = 0;
        _lastDisplayTicks = 0;
        Volatile.Write(ref _liveUserPosition, 0);
        Volatile.Write(ref _liveActualVelocity, 0);

        _motor = _factory.Create(nodeId);
        _motor.StateChanged += OnStateChanged;
        _motor.DataUpdated += OnMotorDataUpdated;
        _sdoMonitor = new SdoRealtimeMonitor(nodeId, _sdoSnapshotStore, _sdoTelemetry);
        _sdoMonitor.DataUpdated += OnMonitorDataUpdated;
        ApplySdoRealtimeMonitorState(logMessage: false);
        _controlData = MotorRealtimeData.Empty;
        _firmwareVersionRead = false;
        _firmwareVersionReadInProgress = false;
        FirmwareVersion = "伺服软件版本: 读取中...";
        _nmt.NodeStateChanged += OnNmtStateChanged;

        // 查询当前NMT状态
        var currentState = _nmt.GetNodeState(nodeId);
        NmtStateText = currentState switch
        {
            NmtState.Operational => "运行节点",
            NmtState.PreOperational => "预操作",
            NmtState.Stopped => "停止节点",
            NmtState.Initializing => "未激活",
            _ => "未知"
        };
        NmtStateColor = currentState switch
        {
            NmtState.Operational => "#2E7D32",
            NmtState.PreOperational => "#F57C00",
            NmtState.Stopped => "#C62828",
            NmtState.Initializing => "#1565C0",
            _ => "#888888"
        };
        TryStartFirmwareVersionRead(currentState, force: true);

        ResetDisplay();
        ActiveNodeId = $"节点 0x{nodeId:X2}";
        AppendLog($"已切换到节点 0x{nodeId:X2}，SDO 实时监控已启用");
    }

    // ── TPDO 配置 ────────────────────────────────────────────

    public void SetSdoRealtimeMonitorEnabled(bool enabled)
    {
        if (_sdoRealtimeMonitorEnabled == enabled) return;
        _sdoRealtimeMonitorEnabled = enabled;
        ApplySdoRealtimeMonitorState(logMessage: true);
    }

    private void ApplySdoRealtimeMonitorState(bool logMessage)
    {
        if (_sdoMonitor is null) return;

        if (_sdoRealtimeMonitorEnabled)
        {
            if (_sdoMonitor.IsRunning) return;
            _sdoMonitor.Start();
            if (logMessage) AppendLog("已恢复SDO实时监控");
        }
        else
        {
            if (!_sdoMonitor.IsRunning) return;
            _sdoMonitor.Stop();
            if (logMessage) AppendLog("数据采集中，已暂停SDO实时监控");
        }
    }

    [RelayCommand]
    private async Task ConfigureTpdoAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.ConfigureTpdo", out var writeLease))
            return;

        using var _ = writeLease;
        AppendLog("正在配置 TPDO 映射...");
        bool ok = await _motor.ConfigureTpdoAsync();
        AppendLog(ok ? "TPDO 配置完成，实时数据将自动更新" : "TPDO 配置失败，请检查节点状态");
    }

    /// <summary>自动配置 TPDO（由 NodeWorkspaceManager 在创建工作区时调用）</summary>
    public async Task AutoConfigureTpdoAsync()
    {
        if (_motor is null) return;
        if (!TryAcquireWrite("MotorControl.AutoConfigureTpdo", out var writeLease))
            return;

        using var _ = writeLease;
        AppendLog("自动配置 TPDO 映射...");
        bool ok = await _motor.ConfigureTpdoAsync();
        AppendLog(ok ? "TPDO 自动配置完成" : "TPDO 自动配置失败，请手动配置");
    }

    // ── 状态机命令 ──────────────────────────────────────────

    [RelayCommand]
    private async Task EnableAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        var writeLease = await TryAcquireWriteWithPreemptionAsync("MotorControl.Enable");
        if (writeLease is null)
            return;

        using var _ = writeLease;
        AppendLog("正在使能...");
        AppendLog(await _motor.EnableAsync() ? "使能成功" : "使能失败");
    }

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        var writeLease = await TryAcquireWriteWithPreemptionAsync("MotorControl.Disable");
        if (writeLease is null)
            return;

        using var _ = writeLease;
        AppendLog("正在去使能...");
        AppendLog(await _motor.DisableAsync() ? "去使能成功" : "去使能失败");
    }

    [RelayCommand]
    private async Task FaultResetAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        var writeLease = await TryAcquireWriteWithPreemptionAsync("MotorControl.FaultReset");
        if (writeLease is null)
            return;

        using var _ = writeLease;
        AppendLog("故障复位...");
        AppendLog(await _motor.FaultResetAsync() ? "复位成功" : "复位失败");
    }

    [RelayCommand]
    private async Task QuickStopAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        var writeLease = await TryAcquireWriteWithPreemptionAsync("MotorControl.QuickStop");
        if (writeLease is null)
            return;

        using var _ = writeLease;
        AppendLog("快速停止...");
        AppendLog(await _motor.QuickStopAsync() ? "快速停止已发送" : "快速停止失败");
    }

    // ── 速度模式命令 ─────────────────────────────────────────

    [RelayCommand]
    private async Task SetVelParamsAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.SetVelParams", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(VelAccelMs, out int accel) || accel < 0) { AppendLog("加速时间无效"); return; }
        if (!int.TryParse(VelDecelMs, out int decel) || decel < 0) { AppendLog("减速时间无效"); return; }
        bool r1 = await _motor.SetVelocityAccelAsync(accel);
        bool r2 = await _motor.SetVelocityDecelAsync(decel);
        AppendLog(r1 && r2 ? $"速度参数已写入: 加速={accel}ms 减速={decel}ms" : "速度参数写入部分失败");
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.Run", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(TargetVelocity, out int rpm)) { AppendLog("速度值无效"); return; }
        if (!await EnsureModeAsync(Cia402Mode.ProfileVelocity)) return;
        bool ok = await _motor.SetVelocityAsync(rpm);
        AppendLog(ok ? $"速度指令已发送: {rpm} rpm" : "速度指令失败");
    }

    [RelayCommand]
    private async Task RunReverseAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.RunReverse", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(TargetVelocity, out int rpm)) { AppendLog("速度值无效"); return; }
        if (!await EnsureModeAsync(Cia402Mode.ProfileVelocity)) return;
        bool ok = await _motor.SetVelocityAsync(-rpm);
        AppendLog(ok ? $"反转指令已发送: {-rpm} rpm" : "反转指令失败");
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (IsVelCycleRunning)
        {
            await StopVelCycleAsync();
            return;
        }
        if (!TryAcquireWrite("MotorControl.Stop", out var writeLease))
            return;

        using var _ = writeLease;
        var stopped = await _motor.StopAsync();
        AppendLog(stopped ? "停止指令已发送" : "停止指令失败");
    }

    // ── JOG 点动命令 ─────────────────────────────────────────

    [RelayCommand]
    private async Task JogForwardAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.JogForward", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(TargetVelocity, out int rpm) || rpm <= 0) { AppendLog("JOG 速度无效"); return; }
        if (!await EnsureModeAsync(Cia402Mode.ProfileVelocity)) return;
        await _motor.SetVelocityAsync(rpm);
    }

    [RelayCommand]
    private async Task JogReverseAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.JogReverse", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(TargetVelocity, out int rpm) || rpm <= 0) { AppendLog("JOG 速度无效"); return; }
        if (!await EnsureModeAsync(Cia402Mode.ProfileVelocity)) return;
        await _motor.SetVelocityAsync(-rpm);
    }

    [RelayCommand]
    private async Task JogStopAsync()
    {
        if (_motor is null) return;
        var writeLease = await TryAcquireWriteWithPreemptionAsync("MotorControl.JogStop");
        if (writeLease is null)
            return;

        using var _ = writeLease;
        await _motor.StopAsync();
    }

    // ── 速度正反转循环命令 ───────────────────────────────────

    [RelayCommand]
    private async Task StartVelCycle()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (IsVelCycleRunning) { AppendLog("速度循环已在运行中"); return; }
        if (!int.TryParse(TargetVelocity,    out int rpm)    || rpm <= 0)   { AppendLog("循环速度无效（>0）"); return; }
        if (!int.TryParse(VelCycleForwardMs, out int fwdMs)  || fwdMs <= 0) { AppendLog("正转时间无效（>0）"); return; }
        if (!int.TryParse(VelCycleReverseMs, out int revMs)  || revMs <= 0) { AppendLog("反转时间无效（>0）"); return; }
        if (!int.TryParse(VelCycleStopMs,    out int stopMs) || stopMs < 0) { AppendLog("停止时间无效（≥0）"); return; }
        if (!int.TryParse(VelCycleLoops,     out int loops)  || loops < 0)  { AppendLog("循环次数无效（≥0）"); return; }

        if (!TryAcquireWrite("MotorControl.VelocityCycle", out var cycleLease))
            return;

        if (!await EnsureModeAsync(Cia402Mode.ProfileVelocity))
        {
            cycleLease.Dispose();
            return;
        }

        ReleaseVelCycleLease();
        _velCycleLease = cycleLease;

        try
        {
            _velCycleEngine?.Dispose();
            _velCycleEngine = new VelocityCycleEngine((v, ct) => _motor.SetVelocityAsync(v, ct), () => _controlData.ActualVelocity, _timings);
            _velCycleEngine.StatusChanged += msg => AppendLog(msg);
            _velCycleEngine.Completed += () => _dispatcher.Invoke(() =>
            {
                IsVelCycleRunning = false;
                ReleaseVelCycleLease();
            });
            _velCycleEngine.Start(rpm, fwdMs, revMs, stopMs, loops);
            IsVelCycleRunning = true;
        }
        catch
        {
            ReleaseVelCycleLease();
            throw;
        }
    }

    [RelayCommand]
    private async Task StopVelCycleAsync()
    {
        _velCycleEngine?.Stop();
        IsVelCycleRunning = false;
        if (_motor is not null)
            await _motor.StopAsync();
        ReleaseVelCycleLease();
        AppendLog("正反转循环已停止");
    }

    public async Task StopAllCyclesAsync()
    {
        if (IsVelCycleRunning)
            await StopVelCycleAsync();
        if (_cycleEngine?.IsRunning == true)
        {
            _cycleEngine.Stop();
            ReleasePositionCycleLease();
            // 复位运行标志，确保数据采集页联动能感知往复已停止并收尾自动记录
            IsCycleRunning = false;
        }
    }

    [RelayCommand]
    private async Task SetHomingParam2034Async()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!int.TryParse(HomingParam2034, out int value)) { AppendLog("0x2034 参数格式错误"); return; }
        if (!TryAcquireWrite("MotorControl.SetHomingParam2034", out var writeLease))
            return;

        using var _ = writeLease;
        bool ok = await _motor.SetHomingParam2034Async(value);
        AppendLog(ok ? $"0x2034 已写入: {value}" : "0x2034 写入失败");
    }

    // ── 回零模式命令 ─────────────────────────────────────────

    [RelayCommand]
    private async Task HomingBlockingAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!int.TryParse(HomingTimeout, out int timeout) || timeout <= 0) { AppendLog("超时时间无效"); return; }
        if (!TryAcquireWrite("MotorControl.HomingBlocking", out var writeLease))
            return;

        _homingCts?.Cancel();
        _homingCts = new CancellationTokenSource();
        IsHomingBlocking = true;

        try
        {
            using var _ = writeLease;
            AppendLog($"堵转回零启动，等待完成（最多 {timeout}s）...");
            bool ok = await _motor.HomingBlockingAsync(timeout, _homingCts.Token);
            if (!ok)
            {
                await _motor.DisableAsync();
                AppendLog("堵转回零失败或超时，已去使能");
            }
            else
            {
                AppendLog("堵转回零完成，原点已设定");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("堵转回零已中止");
        }
        finally
        {
            IsHomingBlocking = false;
        }
    }

    [RelayCommand]
    private async Task StopHomingBlockingAsync()
    {
        if (_motor is null) return;
        AppendLog("正在中止堵转回零...");
        await _motor.DisableAsync();
        _homingCts?.Cancel();
    }

    [RelayCommand]
    private async Task HomingSetCurrentAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.HomingSetCurrent", out var writeLease))
            return;

        using var _ = writeLease;
        AppendLog("记录当前位置为原点...");
        bool ok = await _motor.HomingSetCurrentAsync();
        AppendLog(ok ? "当前位置已设为原点（0x6064=0）" : "设置原点失败");
    }

    // ── 位置往复模式命令 ─────────────────────────────────────

    [RelayCommand]
    private void StartPositionCycle()
    {
        if (!TryParsePositionCycleInputs(out int posA, out int posB, out int win, out int loops, out int vel, out int accel, out int decel, out int dwell))
            return;

        if (!TryAcquireWrite("MotorControl.PositionCycle", out var cycleLease))
            return;

        StartPositionCycleCore(cycleLease, posA, posB, win, loops, vel, accel, decel, dwell);
    }

    /// <summary>供数据采集页一键启动位置往复：自动确保位置模式与使能状态</summary>
    [RelayCommand]
    private async Task StartPositionCycleAutoAsync()
    {
        if (!TryParsePositionCycleInputs(out int posA, out int posB, out int win, out int loops, out int vel, out int accel, out int decel, out int dwell))
            return;

        if (!TryAcquireWrite("MotorControl.PositionCycle", out var cycleLease))
            return;

        if (!IsTpdoFresh() && !_sdoRealtimeMonitorEnabled)
        {
            SetPositionCycleStatus("警告：SDO 实时监控已暂停且未收到 TPDO，位置反馈可能滞后");
        }

        try
        {
            bool isEnabled = (_controlData.StatusWord & 0x6F) == 0x27;
            bool needEnable = !isEnabled;

            if (_controlData.ActualMode != (sbyte)Cia402Mode.ProfilePosition)
            {
                if (isEnabled)
                {
                    SetPositionCycleStatus("切换位置模式前正在去使能...");
                    await _motor!.DisableAsync();
                    needEnable = true;
                }

                SetPositionCycleStatus("正在切换到位置模式...");
                if (!await _motor!.SetModeAsync(Cia402Mode.ProfilePosition))
                {
                    SetPositionCycleStatus("切换位置模式失败");
                    cycleLease.Dispose();
                    return;
                }
            }

            if (needEnable)
            {
                SetPositionCycleStatus("正在使能电机...");
                if (!await _motor!.EnableAsync())
                {
                    SetPositionCycleStatus("电机使能失败");
                    cycleLease.Dispose();
                    return;
                }
            }

            StartPositionCycleCore(cycleLease, posA, posB, win, loops, vel, accel, decel, dwell);
        }
        catch (Exception ex)
        {
            cycleLease.Dispose();
            SetPositionCycleStatus($"启动异常: {ex.Message}");
        }
    }

    private bool TryParsePositionCycleInputs(out int posA, out int posB, out int win, out int loops, out int vel, out int accel, out int decel, out int dwell)
    {
        posA = posB = win = loops = vel = accel = decel = dwell = 0;
        if (_motor is null) { SetPositionCycleStatus("请先设置节点 ID"); return false; }
        if (IsCycleRunning) { SetPositionCycleStatus("位置往复已在运行中"); return false; }
        if (!int.TryParse(PositionA,           out posA))  { SetPositionCycleStatus("位置 A 无效"); return false; }
        if (!int.TryParse(PositionB,           out posB))  { SetPositionCycleStatus("位置 B 无效"); return false; }
        if (!int.TryParse(PositionWindow,      out win))   { SetPositionCycleStatus("到位误差无效"); return false; }
        if (!int.TryParse(LoopCount,           out loops)) { SetPositionCycleStatus("循环次数无效"); return false; }
        if (!int.TryParse(CycleProfileVelocity, out vel)  || vel < 0)  { SetPositionCycleStatus("运动速度无效（≥0，0=不修改）"); return false; }
        if (!int.TryParse(CycleAccelMs,        out accel) || accel < 0){ SetPositionCycleStatus("加速时间无效（≥0，0=不修改）"); return false; }
        if (!int.TryParse(CycleDecelMs,        out decel) || decel < 0){ SetPositionCycleStatus("减速时间无效（≥0，0=不修改）"); return false; }
        // 停留时间允许留空（= 不停留）；非法或负数拒绝
        if (!string.IsNullOrWhiteSpace(CycleDwellMs) &&
            (!int.TryParse(CycleDwellMs, out dwell) || dwell < 0))
        {
            SetPositionCycleStatus("停留时间无效（≥0）");
            return false;
        }
        return true;
    }

    private void StartPositionCycleCore(IDisposable cycleLease, int posA, int posB, int win, int loops, int vel, int accel, int decel, int dwell)
    {
        ReleasePositionCycleLease();
        _positionCycleLease = cycleLease;

        try
        {
            _cycleEngine?.Dispose();
            _cycleEngine = new PositionCycleEngine(
                (pos, ct) => _motor!.SetPositionAsync(pos, ct),
                (rpm, ct) => _motor!.SetProfileVelocityAsync(rpm, ct),
                (ms,  ct) => _motor!.SetProfileAccelAsync(ms, ct),
                (ms,  ct) => _motor!.SetProfileDecelAsync(ms, ct),
                () => Volatile.Read(ref _liveUserPosition),
                () => Volatile.Read(ref _liveActualVelocity),
                _timings);

            _cycleEngine.StatusChanged += msg => SetPositionCycleStatus(msg);
            _cycleEngine.Completed += () => _dispatcher.Invoke(() =>
            {
                IsCycleRunning = false;
                ReleasePositionCycleLease();
            });
            _cycleEngine.Start(posA, posB, win, loops, vel, accel, decel, dwell);
            IsCycleRunning = true;
            SetPositionCycleStatus($"往复运动启动 A={posA} B={posB} 误差={win} 循环={(loops == 0 ? "∞" : loops)} " +
                      $"速度={(vel > 0 ? vel + "rpm" : "不变")} 加速={(accel > 0 ? accel + "ms" : "不变")} 减速={(decel > 0 ? decel + "ms" : "不变")} " +
                      $"停留={(dwell > 0 ? dwell + "ms" : "无")}");
        }
        catch
        {
            ReleasePositionCycleLease();
            throw;
        }
    }

    private void SetPositionCycleStatus(string msg)
    {
        AppendLog(msg);
        _dispatcher.Invoke(() => PositionCycleStatusText = msg);
    }

    [RelayCommand]
    private void StopPositionCycle()
    {
        _cycleEngine?.Stop();
        IsCycleRunning = false;
        ReleasePositionCycleLease();
        SetPositionCycleStatus("往复运动已停止");
    }

    // ── 力矩模式命令 ─────────────────────────────────────────

    [RelayCommand]
    private async Task SetTorqueAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.SetTorque", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(TargetTorque, out int torque)) { AppendLog("转矩值无效"); return; }
        if (!await EnsureModeAsync(Cia402Mode.ProfileTorque)) return;
        bool ok = await _motor.SetTorqueAsync(torque);
        if (ok && _motor.State != Cia402State.OperationEnabled)
            await _motor.EnableAsync();
        AppendLog(ok ? $"转矩指令已发送: {torque} (×0.1%)" : "转矩指令失败");
    }

    [RelayCommand]
    private async Task SetTorqueParamsAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!TryAcquireWrite("MotorControl.SetTorqueParams", out var writeLease))
            return;

        using var _ = writeLease;
        if (!int.TryParse(MaxSpeedRpm, out int maxRpm)) { AppendLog("最大速度无效"); return; }
        if (!int.TryParse(AccelMs,     out int accel))  { AppendLog("加减速时间无效"); return; }
        bool r1 = await _motor.SetTorqueMaxSpeedAsync(maxRpm);
        bool r2 = await _motor.SetTorqueRampAsync(accel);
        AppendLog(r1 && r2 ? $"力矩参数已设置: 最大速度={maxRpm}rpm 加减速={accel}ms"
                           : "力矩参数设置部分失败");
    }

    // ── 内部辅助 ────────────────────────────────────────────

    private void OnStateChanged(Cia402State state)
    {
        AppendLog($"状态变化 → {state}");
    }

    private void OnNmtStateChanged(byte nodeId, NmtState state)
    {
        if (nodeId != _nodeId) return;

        _dispatcher.Invoke(() =>
        {
            NmtStateText = state switch
            {
                NmtState.Operational => "运行节点",
                NmtState.PreOperational => "预操作",
                NmtState.Stopped => "停止节点",
                NmtState.Initializing => "未激活",
                _ => "未知"
            };
            NmtStateColor = state switch
            {
                NmtState.Operational => "#2E7D32",
                NmtState.PreOperational => "#F57C00",
                NmtState.Stopped => "#C62828",
                NmtState.Initializing => "#1565C0",
                _ => "#888888"
            };
        });

        TryStartFirmwareVersionRead(state, force: false);
    }

    /// <summary>TPDO 实时数据（50ms 周期），优先作为位置/速度来源</summary>
    private void OnMotorDataUpdated(MotorRealtimeData data)
    {
        _lastTpdoTicks = Environment.TickCount64;
        Volatile.Write(ref _liveUserPosition, data.UserPosition);
        Volatile.Write(ref _liveActualVelocity, data.ActualVelocity);
        _controlData = data;

        // 显示限频，避免 TPDO 多通道高频刷新拖慢 UI
        long now = _lastTpdoTicks;
        if (now - _lastDisplayTicks < 50) return;
        _lastDisplayTicks = now;
        UpdateRealtimeDisplay(data);
    }

    /// <summary>SDO 快照数据：TPDO 新鲜时忽略，避免滞后值覆盖实时值</summary>
    private void OnMonitorDataUpdated(MotorRealtimeData data)
    {
        if (IsTpdoFresh()) return;

        Volatile.Write(ref _liveUserPosition, data.UserPosition);
        Volatile.Write(ref _liveActualVelocity, data.ActualVelocity);
        _controlData = data;
        UpdateRealtimeDisplay(data);
    }

    private bool IsTpdoFresh()
        => _lastTpdoTicks != 0 && Environment.TickCount64 - _lastTpdoTicks < 1000;

    private void UpdateRealtimeDisplay(MotorRealtimeData data)
    {
        _dispatcher.Invoke(() =>
        {
            // 左侧使能状态仅按状态字低字节判断：
            // (lowByte & 0x6F) == 0x27 => Operation Enabled
            UpdateEnableStateDisplay(data.StatusWord);
            StatusWordText    = $"0x{data.StatusWord:X4}";
            ActualVelocity    = data.ActualVelocity;
            AbsolutePosition  = data.AbsolutePosition;
            ActualTorque      = data.ActualTorque;
            ActualCurrentText = $"{data.ActualCurrent / 10.0:F1}";
            BusVoltage        = data.BusVoltage;
            AlarmCodeText     = AlarmDecoder.Decode(data.AlarmCode);
            AlarmCodeDesc     = AlarmDecoder.GetDescription(data.AlarmCode);
            CoilTemperature   = data.CoilTemperature;
            ModuleTemperature = data.ModuleTemperature;
            Encoder2Position  = data.Encoder2Position;
            InternalEncoder   = data.InternalEncoder;
            ActualModeText    = $"0x{data.ActualMode:X2}";
            UserPosition      = data.UserPosition;
            if (!_hasRealtimeData)
            {
                _hasRealtimeData = true;
                OnPropertyChanged(nameof(HasRealtimeData));
            }
        });
    }

    private void UpdateEnableStateDisplay(ushort statusWord)
    {
        if (statusWord == 0)
        {
            StateText = "未知";
            StateColor = "#888888";
            return;
        }

        var lowByte = (byte)(statusWord & 0x00FF);
        if ((lowByte & 0x4F) == 0x08)
        {
            StateText = "故障";
            StateColor = "#C62828";
            return;
        }

        if ((lowByte & 0x6F) == 0x07)
        {
            StateText = "快速停机";
            StateColor = "#E65100";
            return;
        }

        if ((lowByte & 0x6F) == 0x27)
        {
            StateText = "已使能";
            StateColor = "#2E7D32";
            return;
        }

        StateText = "未使能";
        StateColor = "#888888";
    }

    /// <summary>供界面点击重新读取伺服软件版本</summary>
    public async Task RefreshFirmwareVersionAsync()
    {
        if (_motor is null || _firmwareVersionReadInProgress)
            return;

        _firmwareVersionRead = false;
        _firmwareVersionReadInProgress = true;
        FirmwareVersion = "伺服软件版本: 读取中...";
        await ReadFirmwareVersionAsync(_motor, _nodeId);
    }

    private void TryStartFirmwareVersionRead(NmtState state, bool force)
    {
        if (_motor is null || _firmwareVersionRead || _firmwareVersionReadInProgress)
            return;

        if (!force && state is not (NmtState.PreOperational or NmtState.Operational))
            return;

        _firmwareVersionReadInProgress = true;
        var expectedNodeId = _nodeId;
        var motor = _motor;
        _ = ReadFirmwareVersionAsync(motor, expectedNodeId);
    }

    private async Task ReadFirmwareVersionAsync(IMotorController motor, byte expectedNodeId)
    {
        try
        {
            var ver = await motor.ReadFirmwareVersionAsync();
            _dispatcher.Invoke(() =>
            {
                if (expectedNodeId != _nodeId)
                    return;

                FirmwareVersion = $"伺服软件版本: {ver}";
                _firmwareVersionRead = true;
                _firmwareVersionReadInProgress = false;
            });
        }
        catch
        {
            _dispatcher.Invoke(() =>
            {
                if (expectedNodeId != _nodeId)
                    return;

                _firmwareVersionReadInProgress = false;
                if (!_firmwareVersionRead)
                    FirmwareVersion = "伺服软件版本: 未知";
            });
        }
    }

    private void ResetDisplay()
    {
        _controlData = MotorRealtimeData.Empty;
        StateText = "Unknown"; StateColor = "#888888"; StatusWordText = "0x0000";
        ActualVelocity = 0; AbsolutePosition = 0; ActualTorque = 0;
        ActualCurrentText = "0.0"; BusVoltage = 0; AlarmCodeText = "无"; AlarmCodeDesc = "";
        CoilTemperature = 0; ModuleTemperature = 0; Encoder2Position = 0; InternalEncoder = 0;
        ActualModeText = "-"; UserPosition = 0;
        if (_hasRealtimeData)
        {
            _hasRealtimeData = false;
            OnPropertyChanged(nameof(HasRealtimeData));
        }
    }

    private bool TryAcquireWrite(string owner, out IDisposable lease)
    {
        if (TryAcquireWriteCore(owner, out lease))
            return true;

        var busyOwner = _broker.GetOwner(_nodeId, NodeTaskKind.Write);
        AppendLog(TaskLogger.FormatAcquireFailed(_nodeId, owner, NodeTaskKind.Write, busyOwner));
        return false;
    }

    private bool TryAcquireWriteCore(string owner, out IDisposable lease)
    {
        lease = null!;
        if (_broker.TryAcquire(_nodeId, NodeTaskKind.Write, owner, out var rawLease) && rawLease is not null)
        {
            lease = rawLease;
            return true;
        }
        return false;
    }

    private async Task<IDisposable?> TryAcquireWriteWithPreemptionAsync(string owner)
    {
        if (TryAcquireWriteCore(owner, out var lease))
            return lease;

        var busyOwner = _broker.GetOwner(_nodeId, NodeTaskKind.Write);
        if (!IsPreemptibleOwner(busyOwner))
        {
            AppendLog(TaskLogger.FormatAcquireFailed(_nodeId, owner, NodeTaskKind.Write, busyOwner));
            return null;
        }

        await PreemptOwnerAsync(busyOwner!);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            if (TryAcquireWriteCore(owner, out lease))
                return lease;
            await Task.Delay(20);
        }

        busyOwner = _broker.GetOwner(_nodeId, NodeTaskKind.Write);
        AppendLog(TaskLogger.FormatAcquireFailed(_nodeId, owner, NodeTaskKind.Write, busyOwner));
        return null;
    }

    private static bool IsPreemptibleOwner(string? owner)
        => owner is "MotorControl.VelocityCycle"
            or "MotorControl.PositionCycle"
            or "MotorControl.HomingBlocking"
            or "MotorControl.JogForward"
            or "MotorControl.JogReverse";

    private async Task PreemptOwnerAsync(string owner)
    {
        switch (owner)
        {
            case "MotorControl.VelocityCycle":
                AppendLog("检测到速度循环占用，正在中断...");
                await StopVelCycleAsync();
                return;

            case "MotorControl.PositionCycle":
                AppendLog("检测到往复循环占用，正在中断...");
                StopPositionCycle();
                return;

            case "MotorControl.HomingBlocking":
                AppendLog("检测到堵转回零占用，正在中断...");
                _homingCts?.Cancel();
                return;

            case "MotorControl.JogForward":
            case "MotorControl.JogReverse":
                AppendLog("检测到 JOG 占用，正在等待释放...");
                return;
        }
    }

    private void ReleaseVelCycleLease()
    {
        _velCycleLease?.Dispose();
        _velCycleLease = null;
    }

    private void ReleasePositionCycleLease()
    {
        _positionCycleLease?.Dispose();
        _positionCycleLease = null;
    }

    private void ReleaseCycleLeases()
    {
        ReleaseVelCycleLease();
        ReleasePositionCycleLease();
    }

    private async Task<bool> StopMotorImmediatelyAsync()
    {
        if (_motor is null)
            return false;

        if (await _motor.QuickStopAsync())
            return true;

        return await _motor.StopAsync();
    }

    private void AppendLog(string msg)
    {
        _dispatcher.Invoke(() =>
        {
            var lines = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add($"{DateTime.Now:HH:mm:ss.fff}  {msg}");
            if (lines.Count > 300) lines.RemoveAt(0);
            Log = string.Join('\n', lines);
        });
    }

    public void Dispose()
    {
        StopLogRecorder();
        _cycleEngine?.Dispose();
        _velCycleEngine?.Dispose();
        ReleaseCycleLeases();
        _nmt.NodeStateChanged -= OnNmtStateChanged;
        if (_sdoMonitor is not null)
        {
            _sdoMonitor.DataUpdated -= OnMonitorDataUpdated;
            _sdoMonitor.Dispose();
            _sdoMonitor = null;
        }
        if (_motor is not null)
        {
            _motor.StateChanged -= OnStateChanged;
            _motor.DataUpdated -= OnMotorDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }
    }
}
