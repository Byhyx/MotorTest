using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;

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
            StateText = "\u8D85\u65F6\u79BB\u7EBF";
            StateColor = "#757575";
            return;
        }

        StateText = State switch
        {
            NmtState.Operational    => "\u8FD0\u884C\u8282\u70B9",
            NmtState.PreOperational => "\u9884\u64CD\u4F5C",
            NmtState.Stopped        => "\u505C\u6B62\u8282\u70B9",
            NmtState.Initializing   => "\u672A\u6FC0\u6D3B",
            _                       => "\u672A\u77E5"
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

        public static ActivationTypeOption Manual() => new("\u624B\u52A8\u6FC0\u6D3B(FF)", 0xFF, false);
        public static ActivationTypeOption Auto() => new("\u81EA\u52A8\u6FC0\u6D3B(55)", 0x55, false);
        public static ActivationTypeOption Illegal(byte value) => new($"\u975E\u6CD5\u503C({value:X2})", value, true);
    }

    private readonly INmtService   _nmt;
    private readonly ISdoClient    _sdo;
    private readonly INodeManager  _nodeManager;
    private readonly IUiDispatcher _dispatcher;
    private readonly INodeWorkspaceManager _workspaceManager;
    private readonly ICanBus _canBus;
    private readonly ISettingsService _settings;

    // --- NMT ---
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
            MonitorNodeId = nodeId.ToString("X");
            SdoNodeId = nodeId.ToString("X");
        });
    }

    // --- 心跳监控 ---
    [ObservableProperty] private string _monitorNodeId  = "";
    [ObservableProperty] private string _monitorTimeout = "";
    [ObservableProperty] private string _monitorLog     = "";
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
        INodeManager nodeManager,
        IUiDispatcher dispatcher,
        INodeWorkspaceManager workspaceManager,
        ICanBus canBus,
        ISettingsService settings)
    {
        _nmt         = nmt;
        _sdo         = sdo;
        _nodeManager = nodeManager;
        _dispatcher  = dispatcher;
        _workspaceManager = workspaceManager;
        _canBus = canBus;
        _settings = settings;

        var cfg = settings.Current.Protocol;
        MonitorNodeId = cfg.DefaultNodeId.ToString("X");
        MonitorTimeout = cfg.HeartbeatTimeoutMs.ToString();
        SdoNodeId = cfg.DefaultNodeId.ToString("X");
        SdoIndex = cfg.DefaultSdoIndex;
        SdoSub = cfg.DefaultSdoSub;
        SelectedActivationType = ActivationTypeOptions.FirstOrDefault(x => x.Value == 0xFF);

        _nmt.NodeStateChanged      += OnNodeStateChanged;
        _nodeManager.NodeTimeout   += OnNodeTimeout;
        _nodeManager.NodeRecovered += OnNodeRecovered;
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
        AppendMonitorLog($"[\u5168\u90E8\u6FC0\u6D3B] \u5DF2\u53D1\u9001 {NodeStates.Count} \u4E2A\u8282\u70B9");
    }

    public void SendActivationCommand(byte nodeId)
    {
        if (nodeId == 0)
            return;

        _canBus.Send(new CanFrame(nodeId, new byte[] { 0x10, 0x10 }));
        AppendMonitorLog($"[\u6FC0\u6D3B] \u8282\u70B9 0x{nodeId:X2}");
    }

    [RelayCommand]
    private async Task StopNodeAsync()
    {
        if (SelectedNode is null) return;
        await _workspaceManager.StopNodeAsync(SelectedNode.NodeId);
        AppendMonitorLog(TaskLogger.FormatMasterStop(SelectedNode.NodeId));
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        await _workspaceManager.StopAllAsync();
        AppendMonitorLog(TaskLogger.FormatGlobalStop());
    }

    private void SendNmt(NmtCommand cmd)
    {
        if (SelectedNode is null) return;
        _nmt.SendCommand(cmd, SelectedNode.NodeId);
    }

    public event Action<string>? ExportLogRequested;

    [RelayCommand]
    private void ExportLog() => ExportLogRequested?.Invoke(MonitorLog);

    [RelayCommand]
    private void ClearMonitorLog() => MonitorLog = string.Empty;

    // --- 心跳监控 ---

    [RelayCommand]
    private void StartMonitor()
    {
        if (!TryParseHexByte(MonitorNodeId, out byte nodeId)) return;
        if (!int.TryParse(MonitorTimeout, out int ms)) return;
        _nodeManager.StartMonitoring(nodeId, ms);
        AppendMonitorLog($"[\u5F00\u59CB\u76D1\u63A7] \u8282\u70B9 0x{nodeId:X2}\uFF0C\u8D85\u65F6 {ms}ms");
    }

    [RelayCommand]
    private void StopMonitor()
    {
        if (!TryParseHexByte(MonitorNodeId, out byte nodeId)) return;
        _nodeManager.StopMonitoring(nodeId);
        AppendMonitorLog($"[\u505C\u6B62\u76D1\u63A7] \u8282\u70B9 0x{nodeId:X2}");
    }

    // --- SDO ---

    [RelayCommand]
    private async Task SdoReadAsync()
    {
        if (!TryParseAddr(out byte nodeId, out var addr)) return;
        SdoResult = "\u8BFB\u53D6\u4E2D...";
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
        if (bytes is null) { SdoResult = "\u6570\u636E\u683C\u5F0F\u9519\u8BEF\uFF08\u793A\u4F8B\uFF1A01 02 03 04\uFF09"; return; }
        SdoResult = "\u5199\u5165\u4E2D...";
        var result = await _sdo.WriteAsync(nodeId, addr, bytes);
        SdoResult = result.Success ? "OK" : $"Abort: 0x{(uint)result.AbortCode:X8}";
    }

    [RelayCommand]
    private async Task ReadActivationTypeAsync()
    {
        if (SelectedNode is null) return;
        byte nodeId = SelectedNode.NodeId;
        _canBus.Send(new CanFrame(nodeId, new byte[] { 0x30, 0x00, 0x32, 0x01, 0x00, 0x00, 0x00, 0x00 }));
        await Task.Delay(100);
    }

    [RelayCommand]
    private async Task WriteActivationTypeAsync()
    {
        if (SelectedNode is null) return;
        if (SelectedActivationType is null)
        {
            AppendMonitorLog("[\u6FC0\u6D3B\u7C7B\u578B] \u8BF7\u5148\u9009\u62E9\u6FC0\u6D3B\u7C7B\u578B");
            return;
        }

        if (SelectedActivationType.IsIllegal)
        {
            AppendMonitorLog("[\u6FC0\u6D3B\u7C7B\u578B] \u5F53\u524D\u4E3A\u975E\u6CD5\u503C\uFF0C\u8BF7\u5207\u6362\u4E3A\u624B\u52A8\u6FC0\u6D3B(FF)\u6216\u81EA\u52A8\u6FC0\u6D3B(55)");
            return;
        }

        byte value = SelectedActivationType.Value;
        byte nodeId = SelectedNode.NodeId;
        _pendingWriteNodeId = nodeId;
        _canBus.Send(new CanFrame(nodeId, new byte[] { 0x30, 0x00, 0x30, 0x01, value, 0x00, 0x00, 0x00 }));
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task SoftResetAsync()
    {
        if (SelectedNode is null) return;
        byte nodeId = SelectedNode.NodeId;
        _canBus.Send(new CanFrame((ushort)(0x600 + nodeId), new byte[] { 0x2F, 0x08, 0x20, 0x00, 0x01, 0x00, 0x00, 0x00 }));
        AppendMonitorLog($"[\u8F6F\u590D\u4F4D] \u8282\u70B9 0x{nodeId:X2}");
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
                AppendMonitorLog($"[\u6FC0\u6D3B\u7C7B\u578B] \u5199\u5165\u6210\u529F \u8282\u70B9 0x{SelectedNode.NodeId:X2}");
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
                NodeStates.Add(item);
                NodeDiscovered?.Invoke(nodeId);
                int timeoutMs = _settings.Current.Protocol.HeartbeatTimeoutMs;
                _nodeManager.StartMonitoring(nodeId, timeoutMs);
            }
            item.State = state;

            bool isOnline = state != NmtState.Unknown;
            _workspaceManager.SetNodeOnlineStatus(nodeId, isOnline);
            NodeOnlineStatusChanged?.Invoke(nodeId, isOnline);
        });
    }

    private void OnNodeTimeout(byte nodeId)
    {
        _dispatcher.Invoke(() =>
        {
            var item = NodeStates.FirstOrDefault(n => n.NodeId == nodeId);
            if (item is not null)
                item.IsTimeout = true;

            _workspaceManager.SetNodeOnlineStatus(nodeId, false);
            NodeOnlineStatusChanged?.Invoke(nodeId, false);
        });
        AppendMonitorLog($"[\u8D85\u65F6] \u8282\u70B9 0x{nodeId:X2}");
    }

    private void OnNodeRecovered(byte nodeId)
    {
        _dispatcher.Invoke(() =>
        {
            var item = NodeStates.FirstOrDefault(n => n.NodeId == nodeId);
            if (item is not null)
                item.IsTimeout = false;

            _workspaceManager.SetNodeOnlineStatus(nodeId, true);
            NodeOnlineStatusChanged?.Invoke(nodeId, true);
        });
        AppendMonitorLog($"[\u6062\u590D] \u8282\u70B9 0x{nodeId:X2}");
    }

    private void AppendMonitorLog(string msg)
    {
        _dispatcher.Invoke(() =>
        {
            var lines = MonitorLog.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add($"{DateTime.Now:HH:mm:ss.fff}  {msg}");
            if (lines.Count > 200) lines.RemoveAt(0);
            MonitorLog = string.Join('\n', lines);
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
        MonitorNodeId = nodeId.ToString("X");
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
        if (_boundTrendChart is not null)
            _boundTrendChart.MileageTextChanged -= OnBoundMileageTextChanged;

        _nmt.NodeStateChanged -= OnNodeStateChanged;
        _nodeManager.NodeTimeout -= OnNodeTimeout;
        _nodeManager.NodeRecovered -= OnNodeRecovered;
        _canBus.FrameReceived -= OnFrameReceived;
    }
}

