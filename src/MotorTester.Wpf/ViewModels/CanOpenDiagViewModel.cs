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

    /// <summary>NMT 节点 ID 变化时广播（已解析为 byte，0 表示无效）</summary>
    public event Action<byte>? ActiveNodeIdChanged;
    public event Action<byte>? NodeDiscovered;

    partial void OnSelectedNodeChanged(NodeStateItem? value)
    {
        if (value is not null)
        {
            MonitorNodeId = value.NodeId.ToString("X");
            SdoNodeId     = value.NodeId.ToString("X");
            ActiveNodeIdChanged?.Invoke(value.NodeId);
        }
    }

    // --- 心跳监控 ---
    [ObservableProperty] private string _monitorNodeId  = "";
    [ObservableProperty] private string _monitorTimeout = "";
    [ObservableProperty] private string _monitorLog     = "";

    // --- SDO ---
    [ObservableProperty] private string _sdoNodeId  = "";
    [ObservableProperty] private string _sdoIndex   = "";
    [ObservableProperty] private string _sdoSub     = "";
    [ObservableProperty] private string _sdoWriteData = "";
    [ObservableProperty] private string _sdoResult  = "";

    // --- 激活类型 ---
    [ObservableProperty] private string _activationType = "";
    private byte _pendingWriteNodeId;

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

        _nmt.NodeStateChanged      += OnNodeStateChanged;
        _nodeManager.NodeTimeout   += OnNodeTimeout;
        _nodeManager.NodeRecovered += OnNodeRecovered;
        _canBus.FrameReceived      += OnFrameReceived;
    }

    // ── NMT 命令 ──────────────────────────────────────────────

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
        _canBus.Send(new CanFrame(nodeId, new byte[] { 0x10, 0x10 }));
        AppendMonitorLog($"[激活] 节点 0x{nodeId:X2}");
    }

    [RelayCommand]
    private void ActivateAllMotors()
    {
        foreach (var node in NodeStates)
        {
            _canBus.Send(new CanFrame(node.NodeId, new byte[] { 0x10, 0x10 }));
        }
        AppendMonitorLog($"[全部激活] 已发送 {NodeStates.Count} 个节点");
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

    // ── 心跳监控 ──────────────────────────────────────────────

    [RelayCommand]
    private void StartMonitor()
    {
        if (!TryParseHexByte(MonitorNodeId, out byte nodeId)) return;
        if (!int.TryParse(MonitorTimeout, out int ms)) return;
        _nodeManager.StartMonitoring(nodeId, ms);
        AppendMonitorLog($"[开始监控] 节点 0x{nodeId:X2}，超时 {ms}ms");
    }

    [RelayCommand]
    private void StopMonitor()
    {
        if (!TryParseHexByte(MonitorNodeId, out byte nodeId)) return;
        _nodeManager.StopMonitoring(nodeId);
        AppendMonitorLog($"[停止监控] 节点 0x{nodeId:X2}");
    }

    // ── SDO ───────────────────────────────────────────────────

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
        _canBus.Send(new CanFrame(nodeId, new byte[] { 0x30, 0x00, 0x32, 0x01, 0x00, 0x00, 0x00, 0x00 }));
        await Task.Delay(100);
    }

    [RelayCommand]
    private async Task WriteActivationTypeAsync()
    {
        if (SelectedNode is null) return;
        if (!byte.TryParse(ActivationType, System.Globalization.NumberStyles.HexNumber, null, out byte value))
        {
            AppendMonitorLog("[激活类型] 输入格式错误");
            return;
        }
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
        AppendMonitorLog($"[软复位] 节点 0x{nodeId:X2}");
        await Task.CompletedTask;
    }

    // ── 内部辅助 ──────────────────────────────────────────────

    private void OnFrameReceived(CanFrame frame)
    {
        if (SelectedNode is null) return;
        ushort expectedCobId = (ushort)(0x580 + SelectedNode.NodeId);
        if (frame.Id == expectedCobId && frame.Data.Length >= 5)
        {
            if (frame.Data[0] == 0x40 && frame.Data[1] == 0x00 && frame.Data[2] == 0x33 && frame.Data[3] == 0x01)
            {
                _dispatcher.Invoke(() => ActivationType = frame.Data[4].ToString("X2"));
            }
            else if (frame.Data[0] == 0x40 && frame.Data[1] == 0x00 && frame.Data[2] == 0x31 && frame.Data[3] == 0x01
                     && _pendingWriteNodeId == SelectedNode.NodeId)
            {
                _pendingWriteNodeId = 0;
                AppendMonitorLog($"[激活类型] 写入成功 节点 0x{SelectedNode.NodeId:X2}");
            }
        }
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

            bool isOnline = state is NmtState.Operational or NmtState.PreOperational or NmtState.Initializing;
            _workspaceManager.SetNodeOnlineStatus(nodeId, isOnline);
        });
    }

    private void OnNodeTimeout(byte nodeId)
    {
        _dispatcher.Invoke(() =>
        {
            var item = NodeStates.FirstOrDefault(n => n.NodeId == nodeId);
            if (item is not null)
                item.IsTimeout = true;
        });
        _workspaceManager.SetNodeOnlineStatus(nodeId, false);
        AppendMonitorLog($"[超时] 节点 0x{nodeId:X2}");
    }

    private void OnNodeRecovered(byte nodeId)
    {
        _dispatcher.Invoke(() =>
        {
            var item = NodeStates.FirstOrDefault(n => n.NodeId == nodeId);
            if (item is not null)
                item.IsTimeout = false;
        });
        _workspaceManager.SetNodeOnlineStatus(nodeId, true);
        AppendMonitorLog($"[恢复] 节点 0x{nodeId:X2}");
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

    public void Dispose()
    {
        _nmt.NodeStateChanged -= OnNodeStateChanged;
        _nodeManager.NodeTimeout -= OnNodeTimeout;
        _nodeManager.NodeRecovered -= OnNodeRecovered;
        _canBus.FrameReceived -= OnFrameReceived;
    }
}
