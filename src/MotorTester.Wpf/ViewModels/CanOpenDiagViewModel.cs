using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class NodeStateItem : ObservableObject
{
    public byte NodeId { get; init; }
    [ObservableProperty] private NmtState _state;
    [ObservableProperty] private string _stateText = "Unknown";
    [ObservableProperty] private string _stateColor = "#888888";
    [ObservableProperty] private bool _isTimeout;

    partial void OnStateChanged(NmtState value)
    {
        UpdateDisplay();
    }

    partial void OnIsTimeoutChanged(bool value)
    {
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        if (IsTimeout)
        {
            StateText = "超时离线";
            StateColor = "#757575";
            return;
        }

        StateText = State switch
        {
            NmtState.Operational    => "运行节点",
            NmtState.PreOperational => "预操作",
            NmtState.Stopped        => "停止节点",
            NmtState.Initializing   => "未激活",
            _                       => "未知"
        };
        StateColor = State switch
        {
            NmtState.Operational    => "#2E7D32",
            NmtState.PreOperational => "#F57C00",
            NmtState.Stopped        => "#C62828",
            NmtState.Initializing   => "#1565C0",
            _                       => "#888888"
        };
    }
}

public partial class CanOpenDiagViewModel : ObservableObject, IDisposable
{
    public sealed class ActivationTypeOption
    {
        public string Display { get; }
        public byte Value { get; }
        public bool IsIllegal { get; }

        private ActivationTypeOption(string display, byte value, bool isIllegal)
        {
            Display = display;
            Value = value;
            IsIllegal = isIllegal;
        }

        public static ActivationTypeOption Manual() => new("手动激活(FF)", 0xFF, false);
        public static ActivationTypeOption Auto() => new("自动激活(55)", 0x55, false);
        public static ActivationTypeOption Illegal(byte value) => new($"非法值({value:X2})", value, true);
    }

    private readonly INmtService   _nmt;
    private readonly ISdoClient    _sdo;
    private readonly IUiDispatcher _dispatcher;
    private readonly INodeWorkspaceManager _workspaceManager;
    private readonly ICanBus _canBus;
    private readonly ISettingsService _settings;
    private readonly ICanTrafficGate? _trafficGate;

    // --- 看门狗 ---
    private Timer? _watchdogTimer;
    private byte _watchdogMasterId;
    private byte _watchdogNodeId;
    private int _watchdogIntervalMs;
    private const int MinWatchdogTimeoutMs = 100;
    private const int MaxWatchdogTimeoutMs = 0xFFFF;
    private const byte MaxCanopenNodeId = 0x7F;
    [ObservableProperty] private string _watchdogMasterIdText = "";
    [ObservableProperty] private string _watchdogTimeoutText = "";
    [ObservableProperty] private bool _isWatchdogRunning;
    [ObservableProperty] private string _watchdogLog = "";
    [ObservableProperty] private bool _isRecordingWatchdogLog;
    [ObservableProperty] private string _watchdogLogFilePath = "";
    private LogFileRecorder? _logRecorder;

    partial void OnIsRecordingWatchdogLogChanged(bool value)
    {
        if (value)
        {
            if (_logRecorder is not null)
                return;
            _logRecorder = new LogFileRecorder("看门狗日志", null, DateTime.Now);
            _logRecorder.FileChanged += OnWatchdogLogFileChanged;
            _logRecorder.SetBaseline(WatchdogLog);
            OnWatchdogLogFileChanged(_logRecorder.Start());
        }
        else
        {
            StopLogRecorder();
        }
    }

    partial void OnWatchdogLogChanged(string value) => _logRecorder?.WriteDelta(value);

    private void OnWatchdogLogFileChanged(string path) => WatchdogLogFilePath = path;

    private void StopLogRecorder()
    {
        if (_logRecorder is null)
            return;
        _logRecorder.FileChanged -= OnWatchdogLogFileChanged;
        _logRecorder.Dispose();
        _logRecorder = null;
        WatchdogLogFilePath = string.Empty;
    }
    [ObservableProperty] private NodeStateItem? _selectedNode;
    public ObservableCollection<NodeStateItem> NodeStates { get; } = [];
    private byte _activeNodeId;

    /// <summary>NMT 节点 ID 变化时广播（已解析为 byte，0 表示无效）</summary>
    public event Action<byte>? ActiveNodeIdChanged;
    public event Action<byte>? NodeDiscovered;
    public event Action<byte, bool>? NodeOnlineStatusChanged;

    partial void OnSelectedNodeChanged(NodeStateItem? value)
    {
        if (value is not null)
        {
            SetActiveNode(value.NodeId);
            ActiveNodeIdChanged?.Invoke(value.NodeId);
        }
    }

    /// <summary>由外部（MainViewModel）同步当前活动节点，不触发 ActiveNodeIdChanged 事件。</summary>
    public void SyncActiveNode(byte nodeId)
    {
        _dispatcher.Invoke(() =>
        {
            _activeNodeId = nodeId;
            SdoNodeId = nodeId.ToString("X");
        });
    }

    [ObservableProperty] private string _currentMileageText = "0.000000 km";

    // --- SDO ---
    [ObservableProperty] private string _sdoNodeId  = "";
    [ObservableProperty] private string _sdoIndex   = "";
    [ObservableProperty] private string _sdoSub     = "";
    [ObservableProperty] private string _sdoWriteData = "";
    [ObservableProperty] private string _sdoResult  = "";

    // --- 激活类型 ---
    public ObservableCollection<ActivationTypeOption> ActivationTypeOptions { get; } =
    [
        ActivationTypeOption.Manual(),
        ActivationTypeOption.Auto()
    ];
    [ObservableProperty] private ActivationTypeOption? _selectedActivationType;
    private ActivationTypeOption? _illegalActivationTypeOption;
    private byte _pendingWriteNodeId;
    private TrendChartViewModel? _boundTrendChart;

    public CanOpenDiagViewModel(
        INmtService nmt,
        ISdoClient sdo,
        IUiDispatcher dispatcher,
        INodeWorkspaceManager workspaceManager,
        ICanBus canBus,
        ISettingsService settings,
        ICanTrafficGate? trafficGate = null)
    {
        _nmt         = nmt;
        _sdo         = sdo;
        _dispatcher  = dispatcher;
        _workspaceManager = workspaceManager;
        _canBus = canBus;
        _settings = settings;
        _trafficGate = trafficGate;

        var cfg = settings.Current.Protocol;
        WatchdogMasterIdText = cfg.WatchdogMasterId.ToString("X");
        WatchdogTimeoutText = cfg.WatchdogTimeoutMs.ToString();
        SdoNodeId = cfg.DefaultNodeId.ToString("X");
        SdoIndex = cfg.DefaultSdoIndex;
        SdoSub = cfg.DefaultSdoSub;
        SelectedActivationType = ActivationTypeOptions.FirstOrDefault(x => x.Value == 0xFF);

        _nmt.NodeStateChanged      += OnNodeStateChanged;
        _canBus.FrameReceived      += OnFrameReceived;
    }

    // --- NMT 命令 ---

    [RelayCommand]
    private void SendNmtStart() => SendNmt(NmtCommand.StartRemoteNode);

    [RelayCommand]
    private void SendNmtStop() => SendNmt(NmtCommand.StopRemoteNode);

    [RelayCommand]
    private void SendNmtPreOp() => SendNmt(NmtCommand.EnterPreOperational);

    [RelayCommand]
    private void SendNmtReset() => SendNmt(NmtCommand.ResetNode);

    [RelayCommand]
    private void SendNmtResetComm() => SendNmt(NmtCommand.ResetCommunication);

    [RelayCommand]
    private void ActivateSingleMotor(byte nodeId)
    {
        SendActivationCommand(nodeId);
    }

    [RelayCommand]
    private void ActivateAllMotors()
    {
        foreach (var node in NodeStates)
        {
            SendActivationCommand(node.NodeId);
        }
        AppendWatchdogLog($"[全部激活] 已发送 {NodeStates.Count} 个节点");
    }

    public void SendActivationCommand(byte nodeId)
    {
        if (nodeId == 0)
            return;

        SendCanFrame(new CanFrame(nodeId, new byte[] { 0x10, 0x10 }));
        AppendWatchdogLog($"[激活] 节点 0x{nodeId:X2}");
    }

    private void SendCanFrame(CanFrame frame)
    {
        if (_trafficGate?.IsPaused == true)
            return;

        _canBus.Send(frame);
    }

    [RelayCommand]
    private async Task StopNodeAsync()
    {
        if (SelectedNode is null) return;
        await _workspaceManager.StopNodeAsync(SelectedNode.NodeId);
        AppendWatchdogLog(TaskLogger.FormatMasterStop(SelectedNode.NodeId));
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        await _workspaceManager.StopAllAsync();
        AppendWatchdogLog(TaskLogger.FormatGlobalStop());
    }

    private void SendNmt(NmtCommand cmd)
    {
        if (SelectedNode is null) return;
        _nmt.SendCommand(cmd, SelectedNode.NodeId);
    }

    // --- 看门狗 ---

    [RelayCommand]
    private async Task StartWatchdogAsync()
    {
        if (SelectedNode is null) return;
        if (!TryParseWatchdogConfig(out byte masterId, out ushort timeoutMs)) return;

        byte nodeId = SelectedNode.NodeId;

        if (IsWatchdogRunning && _watchdogNodeId != 0 && _watchdogNodeId != nodeId)
        {
            _watchdogTimer?.Dispose();
            _watchdogTimer = null;
            IsWatchdogRunning = false;

            if (!await DisableWatchdogOnNodeAsync(_watchdogNodeId, "switch cleanup")) return;
        }

        // 切换到预操作模式
        _nmt.SendCommand(NmtCommand.EnterPreOperational, nodeId);
        await Task.Delay(100);

        // 配置 0x1016:01（Consumer Heartbeat Time）
        // 数据字节: 超时时间(2字节 LE) + 主站ID(1字节) + 保留(1字节 0x00)
        var data = new byte[]
        {
            (byte)(timeoutMs & 0xFF),
            (byte)((timeoutMs >> 8) & 0xFF),
            masterId,
            0x00
        };
        var addr = new OdAddress(0x1016, 0x01);
        var result = await _sdo.WriteAsync(nodeId, addr, data, new SdoRequestOptions(SdoPriority.Critical));

        if (!result.Success)
        {
            AppendWatchdogLog($"[看门狗] 配置失败: 中止码 0x{(uint)result.AbortCode:X8}");
            _nmt.SendCommand(NmtCommand.StartRemoteNode, nodeId);
            return;
        }

        // 恢复运行状态
        _nmt.SendCommand(NmtCommand.StartRemoteNode, nodeId);

        // 启动心跳发送定时器（发送间隔 = 超时时间 / 3）
        _watchdogMasterId = masterId;
        _watchdogNodeId = nodeId;
        _watchdogIntervalMs = Math.Clamp(timeoutMs / 3, MinWatchdogTimeoutMs, 2000);
        _watchdogTimer?.Dispose();
        _watchdogTimer = new Timer(_ =>
        {
            SendCanFrame(new CanFrame((ushort)(0x700 + _watchdogMasterId), new byte[] { 0x05 }));
        }, null, 0, _watchdogIntervalMs);

        IsWatchdogRunning = true;
        AppendWatchdogLog($"[看门狗] 已启动 | 节点 0x{nodeId:X2} | 主站 0x{masterId:X2} | 超时 {timeoutMs}ms");
    }

    [RelayCommand]
    private async Task StopWatchdogAsync()
    {
        _watchdogTimer?.Dispose();
        _watchdogTimer = null;

        IsWatchdogRunning = false;

        // 写 0x1016:01 为 0 禁用看门狗
        byte nodeId = _watchdogNodeId;
        _watchdogNodeId = 0;
        _watchdogMasterId = 0;
        _watchdogIntervalMs = 0;
        if (nodeId != 0)
        {
            await DisableWatchdogOnNodeAsync(nodeId, "disable");
        }

        AppendWatchdogLog("[看门狗] 已停止");
    }

    private bool TryParseWatchdogConfig(out byte masterId, out ushort timeoutMs)
    {
        masterId = 0;
        timeoutMs = 0;

        if (!TryParseHexByte(WatchdogMasterIdText, out masterId))
        {
            AppendWatchdogLog("[Watchdog] Invalid master ID format.");
            return false;
        }

        if (masterId == 0 || masterId > MaxCanopenNodeId)
        {
            AppendWatchdogLog($"[Watchdog] Master ID out of range: 0x{masterId:X2} (valid: 0x01..0x7F).");
            return false;
        }

        if (!int.TryParse(WatchdogTimeoutText, out int timeout) ||
            timeout < MinWatchdogTimeoutMs ||
            timeout > MaxWatchdogTimeoutMs)
        {
            AppendWatchdogLog($"[Watchdog] Timeout out of range: {WatchdogTimeoutText} (valid: {MinWatchdogTimeoutMs}..{MaxWatchdogTimeoutMs} ms).");
            return false;
        }

        timeoutMs = (ushort)timeout;
        return true;
    }

    private async Task<bool> DisableWatchdogOnNodeAsync(byte nodeId, string actionTag)
    {
        _nmt.SendCommand(NmtCommand.EnterPreOperational, nodeId);
        await Task.Delay(100);

        var result = await _sdo.WriteAsync(nodeId, new OdAddress(0x1016, 0x01),
            new byte[] { 0x00, 0x00, 0x00, 0x00 },
            new SdoRequestOptions(SdoPriority.Critical));

        _nmt.SendCommand(NmtCommand.StartRemoteNode, nodeId);

        if (!result.Success)
        {
            AppendWatchdogLog($"[Watchdog] {actionTag} failed on node 0x{nodeId:X2}: abort=0x{(uint)result.AbortCode:X8}");
            return false;
        }

        return true;
    }

    // --- SDO ---

    [RelayCommand]
    private async Task SdoReadAsync()
    {
        if (!TryParseAddr(out byte nodeId, out var addr)) return;
        SdoResult = "读取中...";
        var result = await _sdo.ReadAsync(nodeId, addr);
        SdoResult = result.Success
            ? $"OK: {BitConverter.ToString(result.Data!)}"
            : $"Abort: 0x{(uint)result.AbortCode:X8}";
    }

    [RelayCommand]
    private async Task SdoWriteAsync()
    {
        if (!TryParseAddr(out byte nodeId, out var addr)) return;
        var bytes = ParseHexBytes(SdoWriteData);
        if (bytes is null) { SdoResult = "数据格式错误（示例：01 02 03 04）"; return; }
        SdoResult = "写入中...";
        var result = await _sdo.WriteAsync(nodeId, addr, bytes);
        SdoResult = result.Success ? "OK" : $"Abort: 0x{(uint)result.AbortCode:X8}";
    }

    [RelayCommand]
    private async Task ReadActivationTypeAsync()
    {
        if (SelectedNode is null) return;
        byte nodeId = SelectedNode.NodeId;
        SendCanFrame(new CanFrame(nodeId, new byte[] { 0x30, 0x00, 0x32, 0x01, 0x00, 0x00, 0x00, 0x00 }));
        await Task.Delay(100);
    }

    [RelayCommand]
    private async Task WriteActivationTypeAsync()
    {
        if (SelectedNode is null) return;
        if (SelectedActivationType is null)
        {
            AppendWatchdogLog("[激活类型] 请先选择激活类型");
            return;
        }

        if (SelectedActivationType.IsIllegal)
        {
            AppendWatchdogLog("[激活类型] 当前为非法值，请切换为手动激活(FF)或自动激活(55)");
            return;
        }

        byte value = SelectedActivationType.Value;
        byte nodeId = SelectedNode.NodeId;
        _pendingWriteNodeId = nodeId;
        SendCanFrame(new CanFrame(nodeId, new byte[] { 0x30, 0x00, 0x30, 0x01, value, 0x00, 0x00, 0x00 }));
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task SoftResetAsync()
    {
        if (SelectedNode is null) return;
        byte nodeId = SelectedNode.NodeId;
        SendCanFrame(new CanFrame((ushort)(0x600 + nodeId), new byte[] { 0x2F, 0x08, 0x20, 0x00, 0x01, 0x00, 0x00, 0x00 }));
        AppendWatchdogLog($"[软复位] 节点 0x{nodeId:X2}");
        await Task.CompletedTask;
    }

    // --- 内部辅助 ---

    private void OnFrameReceived(CanFrame frame)
    {
        if (SelectedNode is null) return;
        ushort expectedCobId = (ushort)(0x580 + SelectedNode.NodeId);
        if (frame.Id == expectedCobId && frame.DataLength >= 5)
        {
            if (frame.GetByte(0) == 0x40 && frame.GetByte(1) == 0x00 && frame.GetByte(2) == 0x33 && frame.GetByte(3) == 0x01)
            {
                _dispatcher.Invoke(() => ApplyActivationTypeFromRaw(frame.GetByte(4)));
            }
            else if (frame.GetByte(0) == 0x40 && frame.GetByte(1) == 0x00 && frame.GetByte(2) == 0x31 && frame.GetByte(3) == 0x01
                     && _pendingWriteNodeId == SelectedNode.NodeId)
            {
                _pendingWriteNodeId = 0;
                AppendWatchdogLog($"[激活类型] 写入成功 节点 0x{SelectedNode.NodeId:X2}");
            }
        }
    }

    partial void OnSelectedActivationTypeChanged(ActivationTypeOption? value)
    {
        if (value is null || value.IsIllegal || _illegalActivationTypeOption is null) return;

        ActivationTypeOptions.Remove(_illegalActivationTypeOption);
        _illegalActivationTypeOption = null;
    }

    private void ApplyActivationTypeFromRaw(byte value)
    {
        var matched = ActivationTypeOptions.FirstOrDefault(x => !x.IsIllegal && x.Value == value);
        if (matched is not null)
        {
            SelectedActivationType = matched;
            return;
        }

        if (_illegalActivationTypeOption is not null)
            ActivationTypeOptions.Remove(_illegalActivationTypeOption);

        _illegalActivationTypeOption = ActivationTypeOption.Illegal(value);
        ActivationTypeOptions.Insert(0, _illegalActivationTypeOption);
        SelectedActivationType = _illegalActivationTypeOption;
    }

    private void OnNodeStateChanged(byte nodeId, NmtState state)
    {
        _dispatcher.Invoke(() =>
        {
            var item = NodeStates.FirstOrDefault(n => n.NodeId == nodeId);
            if (item is null)
            {
                item = new NodeStateItem { NodeId = nodeId };
                var insertIndex = 0;
                while (insertIndex < NodeStates.Count && NodeStates[insertIndex].NodeId < nodeId)
                    insertIndex++;
                NodeStates.Insert(insertIndex, item);
                NodeDiscovered?.Invoke(nodeId);
            }
            item.State = state;

            bool isOnline = state != NmtState.Unknown;
            _workspaceManager.SetNodeOnlineStatus(nodeId, isOnline);
            NodeOnlineStatusChanged?.Invoke(nodeId, isOnline);
        });
    }

    private void AppendWatchdogLog(string msg)
    {
        _dispatcher.Invoke(() =>
        {
            var lines = WatchdogLog.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add($"{DateTime.Now:HH:mm:ss.fff}  {msg}");
            if (lines.Count > 200) lines.RemoveAt(0);
            WatchdogLog = string.Join('\n', lines);
        });
    }

    private bool TryParseAddr(out byte nodeId, out OdAddress addr)
    {
        addr = default;
        if (!TryParseHexByte(SdoNodeId, out nodeId)) return false;
        if (!TryParseHex16(SdoIndex, out ushort index)) return false;
        if (!TryParseHexByte(SdoSub, out byte sub)) return false;
        addr = new OdAddress(index, sub);
        return true;
    }

    private static bool TryParseHexByte(string s, out byte value)
        => byte.TryParse(s.TrimStart('0', 'x'), System.Globalization.NumberStyles.HexNumber, null, out value)
        || byte.TryParse(s, out value);

    private static bool TryParseHex16(string s, out ushort value)
        => ushort.TryParse(s.TrimStart('0', 'x'), System.Globalization.NumberStyles.HexNumber, null, out value)
        || ushort.TryParse(s, out value);

    private static byte[]? ParseHexBytes(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return [];
        var parts = s.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out result[i]))
                return null;
        return result;
    }

    private void SetActiveNode(byte nodeId)
    {
        _activeNodeId = nodeId;
        SdoNodeId = nodeId.ToString("X");
    }

    public void BindTrendChart(TrendChartViewModel? trendChart)
    {
        if (ReferenceEquals(_boundTrendChart, trendChart))
            return;

        if (_boundTrendChart is not null)
            _boundTrendChart.MileageTextChanged -= OnBoundMileageTextChanged;

        _boundTrendChart = trendChart;

        if (_boundTrendChart is not null)
        {
            _boundTrendChart.MileageTextChanged += OnBoundMileageTextChanged;
            CurrentMileageText = _boundTrendChart.MileageText;
        }
        else
        {
            CurrentMileageText = "0.000000 km";
        }

        ResetCurrentMileageCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanResetCurrentMileage))]
    private void ResetCurrentMileage()
    {
        _boundTrendChart?.ResetMileageValue();
    }

    private bool CanResetCurrentMileage() => _boundTrendChart is not null;

    private void OnBoundMileageTextChanged(string text)
    {
        CurrentMileageText = text;
    }

    public void Dispose()
    {
        StopLogRecorder();
        _watchdogTimer?.Dispose();
        _watchdogTimer = null;

        if (_boundTrendChart is not null)
            _boundTrendChart.MileageTextChanged -= OnBoundMileageTextChanged;

        _nmt.NodeStateChanged -= OnNodeStateChanged;
        _canBus.FrameReceived -= OnFrameReceived;
    }
}
