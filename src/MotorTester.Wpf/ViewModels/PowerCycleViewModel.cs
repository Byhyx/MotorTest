using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.PowerCycle;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

/// <summary>TPDO 字段勾选项</summary>
public partial class TpdoFieldItem : ObservableObject
{
    public string FieldName    { get; init; } = "";
    public string DisplayName  { get; init; } = "";
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isCompare;

    partial void OnIsSelectedChanged(bool value)
    {
        if (!value) IsCompare = false;  // 未勾选记录时清除差值勾选
    }
}

public partial class PowerCycleViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _motorFactory;
    private readonly ICanOpenRouter          _router;
    private readonly IModbusClient           _modbus;
    private readonly IUiDispatcher           _dispatcher;
    private readonly INodeCommandBroker      _broker;
    private readonly ICanBus                 _canBus;
    private readonly ISdoClient              _sdo;

    private PowerCycleEngine? _engine;
    private IDisposable? _runLease;
    private IMotorController? _motor;
    private byte _nodeId = 1;

    // ── Modbus 连接配置 ──────────────────────────────────────────────────────
    [ObservableProperty] private string _portName   = "";
    [ObservableProperty] private int    _baudRate   = 9600;
    [ObservableProperty] private bool   _isConnected;
    [ObservableProperty] private string _modbusStatus = "未连接";

    public int[] BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    public ObservableCollection<string> AvailablePorts { get; } = [];

    // ── 指令输入 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private string _powerOffHex = "";
    [ObservableProperty] private string _powerOnHex  = "";

    // ── 测试参数 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private string _nodeIdInput        = "";
    [ObservableProperty] private int    _powerOffDelayS     = 5;
    [ObservableProperty] private int    _loopCount          = 10;
    [ObservableProperty] private bool   _isRecordEnabled    = true;

    // ── 模式选择 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _isVelocityMode     = true;
    [ObservableProperty] private bool   _isPositionMode     = false;

    // ── 速度模式参数 ─────────────────────────────────────────────────────────
    [ObservableProperty] private int    _velocityRpm        = 100;
    [ObservableProperty] private int    _velocityAccelMs    = 200;
    [ObservableProperty] private int    _velocityDecelMs    = 200;
    [ObservableProperty] private int    _runDurationMs      = 3000;

    // ── 位置模式参数 ─────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _isRelativePosition = true;
    [ObservableProperty] private bool   _isAbsolutePosition = false;
    [ObservableProperty] private int    _targetPosition     = 10000;
    [ObservableProperty] private int    _positionWindow     = 100;
    [ObservableProperty] private int    _positionVelocity   = 100;
    [ObservableProperty] private int    _positionAccelMs    = 200;
    [ObservableProperty] private int    _positionDecelMs    = 200;
    [ObservableProperty] private ObservableCollection<int> _positionList = [];

    // ── 延时参数 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private int    _afterEnableDelayMs  = 500;
    [ObservableProperty] private int    _afterDisableDelayMs = 500;

    // ── 状态显示 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _isRunning;
    [ObservableProperty] private string _stateText      = "空闲";
    [ObservableProperty] private int    _completedLoops;
    [ObservableProperty] private string _log            = "";

    // ── 电机状态 ─────────────────────────────────────────────────────────────
    [ObservableProperty] private string _motorStateText  = "Unknown";
    [ObservableProperty] private string _motorStateColor = "#888888";

    // ── TPDO 字段勾选列表 ────────────────────────────────────────────────────
    public ObservableCollection<TpdoFieldItem> TpdoFields { get; } = [];

    public PowerCycleViewModel(
        IMotorControllerFactory motorFactory,
        ICanOpenRouter router,
        IModbusClient modbus,
        IUiDispatcher dispatcher,
        INodeCommandBroker broker,
        ICanBus canBus,
        ISdoClient sdo,
        ISettingsService settings)
    {
        _motorFactory = motorFactory;
        _router       = router;
        _modbus       = modbus;
        _dispatcher   = dispatcher;
        _broker       = broker;
        _canBus       = canBus;
        _sdo          = sdo;

        var cfg = settings.Current.PowerCycle;
        PortName = cfg.ModbusPortName;
        BaudRate = cfg.ModbusBaudRate;
        PowerOffHex = cfg.PowerOffCommand;
        PowerOnHex = cfg.PowerOnCommand;
        NodeIdInput = settings.Current.Protocol.DefaultNodeId.ToString();
        PowerOffDelayS = cfg.PowerOffDelayS;
        LoopCount = cfg.LoopCount;
        VelocityRpm = cfg.VelocityRpm;
        VelocityAccelMs = cfg.VelocityAccelMs;
        VelocityDecelMs = cfg.VelocityDecelMs;
        RunDurationMs = cfg.RunDurationMs;
        PositionVelocity = cfg.PositionVelocity;
        PositionAccelMs = cfg.PositionAccelMs;
        PositionDecelMs = cfg.PositionDecelMs;
        AfterEnableDelayMs = cfg.AfterEnableDelayMs;
        AfterDisableDelayMs = cfg.AfterDisableDelayMs;

        _modbus.StatusChanged += OnModbusStatusChanged;
        OnModbusStatusChanged(_modbus.Status);

        RefreshPorts();

        foreach (var field in PowerCycleRecorder.AllFields)
        {
            TpdoFields.Add(new TpdoFieldItem
            {
                FieldName   = field,
                DisplayName = PowerCycleRecorder.FieldDisplayNames[field],
                IsSelected  = false
            });
        }
    }

    // ── Modbus 连接命令 ──────────────────────────────────────────────────────

    [RelayCommand]
    private void RefreshPorts()
    {
        var ports = SerialPort.GetPortNames().OrderBy(p => p).ToArray();
        AvailablePorts.Clear();
        foreach (var p in ports) AvailablePorts.Add(p);
        if (AvailablePorts.Count > 0 && !AvailablePorts.Contains(PortName))
            PortName = AvailablePorts[0];
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private void Connect()
    {
        try
        {
            _modbus.Connect(new ModbusConfig { PortName = PortName, BaudRate = BaudRate });
        }
        catch (Exception ex)
        {
            ModbusStatus = $"连接失败: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect() => _modbus.Disconnect();

    private bool CanConnect()    => !IsConnected && !IsRunning;
    private bool CanDisconnect() => IsConnected  && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanSendRaw))]
    private async Task SendPowerOffAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        if (!TryAcquireWrite(nodeId, "PowerCycle.ManualPowerOff", out var writeLease))
            return;

        using var _ = writeLease;
        var bytes = ParseHexBytes(PowerOffHex);
        if (bytes is null || bytes.Length == 0) { AppendLog("断电指令格式错误"); return; }
        try { await _modbus.SendRawAsync(bytes); AppendLog($"手动断电指令已发送: {PowerOffHex}"); }
        catch (Exception ex) { AppendLog($"发送失败: {ex.Message}"); }
    }

    [RelayCommand(CanExecute = nameof(CanSendRaw))]
    private async Task SendPowerOnAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        if (!TryAcquireWrite(nodeId, "PowerCycle.ManualPowerOn", out var writeLease))
            return;

        using var _ = writeLease;
        var bytes = ParseHexBytes(PowerOnHex);
        if (bytes is null || bytes.Length == 0) { AppendLog("上电指令格式错误"); return; }
        try { await _modbus.SendRawAsync(bytes); AppendLog($"手动上电指令已发送: {PowerOnHex}"); }
        catch (Exception ex) { AppendLog($"发送失败: {ex.Message}"); }
    }

    private bool CanSendRaw() => IsConnected && !IsRunning;

    private void OnModbusStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsConnected  = status == ModbusConnectionStatus.Connected;
            var cfg = _modbus.CurrentConfig;
            ModbusStatus = status switch
            {
                ModbusConnectionStatus.Connected    => cfg != null ? $"已连接 {cfg.PortName} {cfg.BaudRate}bps" : "已连接",
                ModbusConnectionStatus.Disconnected => "未连接",
                ModbusConnectionStatus.Error        => "连接错误",
                _                                   => "未知"
            };
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
            StartCommand.NotifyCanExecuteChanged();
            SendPowerOffCommand.NotifyCanExecuteChanged();
            SendPowerOnCommand.NotifyCanExecuteChanged();
        });
    }

    // ── 测试控制命令 ─────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }

        var offBytes = ParseHexBytes(PowerOffHex);
        var onBytes  = ParseHexBytes(PowerOnHex);

        if (offBytes is null) { AppendLog("断电指令格式错误，请输入十六进制字节串，如: 01 06 01 00 00 00 89 CA"); return; }
        if (onBytes  is null) { AppendLog("上电指令格式错误"); return; }

        var selectedFields = TpdoFields
            .Where(f => f.IsSelected)
            .Select(f => f.FieldName)
            .ToList();

        var compareFields = TpdoFields
            .Where(f => f.IsSelected && f.IsCompare)
            .Select(f => f.FieldName)
            .ToList();

        var config = new PowerCycleConfig
        {
            NodeId               = nodeId,
            PowerOffCommand      = offBytes,
            PowerOnCommand       = onBytes,
            PowerOffDelayS       = PowerOffDelayS,
            LoopCount            = LoopCount,
            Mode                 = IsVelocityMode ? PowerCycleMode.Velocity : PowerCycleMode.Position,
            VelocityRpm          = VelocityRpm,
            VelocityAccelMs      = VelocityAccelMs,
            VelocityDecelMs      = VelocityDecelMs,
            RunDurationMs        = RunDurationMs,
            PositionType         = IsRelativePosition ? PositionMoveType.Relative : PositionMoveType.Absolute,
            TargetPosition       = TargetPosition,
            PositionWindow       = PositionWindow,
            PositionVelocity     = PositionVelocity,
            PositionAccelMs      = PositionAccelMs,
            PositionDecelMs      = PositionDecelMs,
            PositionList         = [..PositionList],
            AfterEnableDelayMs   = AfterEnableDelayMs,
            AfterDisableDelayMs  = AfterDisableDelayMs,
            RecordFields         = selectedFields,
            CompareFields        = compareFields,
            RecordFilePath       = IsRecordEnabled && selectedFields.Count > 0
                                   ? BuildRecordPath()
                                   : "",
        };

        if (!TryAcquireWrite(nodeId, "PowerCycle.Run", out var runLease))
            return;

        ReleaseRunLease();
        _runLease = runLease;

        try
        {
            _engine?.Dispose();
            _engine = new PowerCycleEngine(_motorFactory, _router, _modbus, _canBus, _sdo);
            _engine.StateChanged += OnEngineStateChanged;
            _engine.LogMessage   += OnEngineLog;
            _engine.Completed    += OnEngineCompleted;
            _engine.Start(config);

            IsRunning = true;
            StartCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
            SendPowerOffCommand.NotifyCanExecuteChanged();
            SendPowerOnCommand.NotifyCanExecuteChanged();
        }
        catch
        {
            ReleaseRunLease();
            throw;
        }
    }

    private bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        if (_engine is null)
        {
            ReleaseRunLease();
            IsRunning = false;
            return;
        }

        _engine.Stop();
    }

    private bool CanStop() => IsRunning;

    [RelayCommand]
    private void ConfigurePositions()
    {
        ConfigurePositionsRequested?.Invoke();
    }

    public event Action? ConfigurePositionsRequested;

    public Task StopAsync()
    {
        if (IsRunning)
            Stop();
        return Task.CompletedTask;
    }

    // ── 电机控制命令 ─────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task EnableAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        EnsureMotor(nodeId);
        if (_motor is null) return;
        AppendLog(await _motor.EnableAsync() ? "使能成功" : "使能失败");
    }

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        EnsureMotor(nodeId);
        if (_motor is null) return;
        AppendLog(await _motor.DisableAsync() ? "去使能成功" : "去使能失败");
    }

    [RelayCommand]
    private async Task QuickStopAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        EnsureMotor(nodeId);
        if (_motor is null) return;
        AppendLog(await _motor.QuickStopAsync() ? "快速停止已发送" : "快速停止失败");
    }

    [RelayCommand]
    private async Task FaultResetAsync()
    {
        if (!TryParseNodeId(out byte nodeId)) { AppendLog("节点 ID 无效"); return; }
        EnsureMotor(nodeId);
        if (_motor is null) return;
        AppendLog(await _motor.FaultResetAsync() ? "复位成功" : "复位失败");
    }

    private void EnsureMotor(byte nodeId)
    {
        if (_motor is not null && _nodeId == nodeId) return;
        if (_motor is not null)
            _motor.StateChanged -= OnMotorStateChanged;
        _nodeId = nodeId;
        _motor = _motorFactory.Create(nodeId);
        _motor.StateChanged += OnMotorStateChanged;
    }

    private void OnMotorStateChanged(Cia402State state)
    {
        _dispatcher.Invoke(() =>
        {
            (MotorStateText, MotorStateColor) = state switch
            {
                Cia402State.Fault              => ("Fault", "#E74C3C"),
                Cia402State.SwitchOnDisabled   => ("Disabled", "#95A5A6"),
                Cia402State.ReadyToSwitchOn    => ("Ready", "#F39C12"),
                Cia402State.SwitchedOn         => ("SwitchedOn", "#3498DB"),
                Cia402State.OperationEnabled   => ("Enabled", "#27AE60"),
                Cia402State.QuickStopActive    => ("QuickStop", "#E67E22"),
                _                              => ("Unknown", "#888888")
            };
        });
    }

    // ── 引擎事件 ─────────────────────────────────────────────────────────────

    private void OnEngineStateChanged()
    {
        if (_engine is null) return;
        _dispatcher.Invoke(() =>
        {
            StateText      = _engine.StatusMessage;
            CompletedLoops = _engine.CompletedLoops;
        });
    }

    private void OnEngineLog(string msg)
    {
        _dispatcher.Invoke(() => AppendLog(msg));
    }

    private void OnEngineCompleted(string csvPath, Dictionary<string, (double Max, double Min)> diffs)
    {
        _dispatcher.Invoke(() =>
        {
            IsRunning = false;
            ReleaseRunLease();
            StateText = _engine?.State == PowerCycleState.Completed
                ? $"完成，共 {CompletedLoops} 次循环"
                : "已停止";

            if (!string.IsNullOrEmpty(csvPath))
                AppendLog($"记录文件已保存: {csvPath}");

            if (diffs.Count > 0)
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("上下电差值统计（使能后 - 上次下使能后）\n");
                foreach (var (field, (max, min)) in diffs)
                {
                    var name = PowerCycleRecorder.FieldDisplayNames.TryGetValue(field, out var n) ? n : field;
                    sb.AppendLine($"{name}");
                    sb.AppendLine($"  最大差值: {max:F2}");
                    sb.AppendLine($"  最小差值: {min:F2}");
                }
                DiffAnalysisCompleted?.Invoke(sb.ToString());
            }

            StartCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
            SendPowerOffCommand.NotifyCanExecuteChanged();
            SendPowerOnCommand.NotifyCanExecuteChanged();
        });
    }

    /// <summary>差值分析完成，参数为格式化结果文本，由 View 层弹框显示</summary>
    public event Action<string>? DiffAnalysisCompleted;

    // ── 辅助 ─────────────────────────────────────────────────────────────────

    private bool TryParseNodeId(out byte nodeId)
    {
        var input = NodeIdInput.Trim();
        if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out nodeId) && nodeId > 0;
        return byte.TryParse(input, out nodeId) && nodeId > 0;
    }

    /// <summary>解析十六进制字节串，支持空格/无分隔符，失败返回 null</summary>
    private static byte[]? ParseHexBytes(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return [];
        var parts = hex.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<byte>();
        foreach (var p in parts)
        {
            if (!byte.TryParse(p, System.Globalization.NumberStyles.HexNumber, null, out byte b))
                return null;
            result.Add(b);
        }
        return [.. result];
    }

    private static string BuildRecordPath()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "PowerCycleLogs");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"powercycle_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
    }

    private bool TryAcquireWrite(byte nodeId, string owner, out IDisposable lease)
    {
        lease = null!;
        if (_broker.TryAcquire(nodeId, NodeTaskKind.Write, owner, out var rawLease) && rawLease is not null)
        {
            lease = rawLease;
            return true;
        }

        var busyOwner = _broker.GetOwner(nodeId, NodeTaskKind.Write);
        AppendLog(TaskLogger.FormatAcquireFailed(nodeId, owner, NodeTaskKind.Write, busyOwner));
        return false;
    }

    private void ReleaseRunLease()
    {
        _runLease?.Dispose();
        _runLease = null;
    }

    private void AppendLog(string msg)
    {
        var lines = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        lines.Add(msg);
        if (lines.Count > 500) lines.RemoveAt(0);
        Log = string.Join('\n', lines);
    }

    public void Dispose()
    {
        _modbus.StatusChanged -= OnModbusStatusChanged;
        ReleaseRunLease();
        _engine?.Dispose();
    }
}
