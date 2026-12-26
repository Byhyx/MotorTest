using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Wpf.ViewModels;
using MotorTester.Wpf.Services;
using System.Windows;

namespace MotorTester.Wpf;

public enum ViewType
{
    NodeControl,
    NodeWorkspace,
    MultiNodeLinkage,
    TestMonitor,
    SoftwareParams
}

public partial class NodeSelectOption : ObservableObject
{
    public byte NodeId { get; }

    [ObservableProperty] private bool _isOnline;

    public string Display => IsOnline
        ? $"节点 0x{NodeId:X2} (在线)"
        : $"节点 0x{NodeId:X2}";

    public NodeSelectOption(byte nodeId)
    {
        NodeId = nodeId;
    }

    partial void OnIsOnlineChanged(bool value)
    {
        OnPropertyChanged(nameof(Display));
    }
}

public partial class MainViewModel : ObservableObject
{
    private readonly INodeWorkspaceManager _workspaceManager;
    private readonly Dictionary<byte, NodeSelectOption> _nodeOptionsById = [];
    private NodeWorkspaceViewModel? _lastActiveWorkspace;
    private bool _isSynchronizingSelection;

    public ConnectionViewModel Connection { get; }
    public RawFrameMonitorViewModel RawFrameMonitor { get; }
    public CanOpenDiagViewModel CanOpenDiag { get; }
    public MultiNodeLinkageViewModel MultiNodeLinkage { get; }
    public TestMonitorViewModel TestMonitor { get; }
    public ModbusFrameMonitorViewModel ModbusFrameMonitor { get; }
    public SoftwareParamsViewModel SoftwareParams { get; }
    public UpdateCoordinator Update { get; }

    public ObservableCollection<NodeWorkspaceViewModel> Workspaces => _workspaceManager.Workspaces;
    public ObservableCollection<NodeSelectOption> NodeOptions { get; } = [];

    [ObservableProperty] private bool _isCheckStationEnabled;
    [ObservableProperty] private NodeSelectOption? _selectedNodeOption;
    [ObservableProperty] private NodeWorkspaceViewModel? _selectedWorkspace;
    [ObservableProperty] private ViewType _currentView = ViewType.NodeControl;

    public string CheckStationButtonText => IsCheckStationEnabled ? "取消检查" : "检查站号";

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        INodeWorkspaceManager workspaceManager,
        MultiNodeLinkageViewModel multiNodeLinkage,
        TestMonitorViewModel testMonitor,
        ModbusFrameMonitorViewModel modbusFrameMonitor,
        SoftwareParamsViewModel softwareParams,
        UpdateCoordinator update)
    {
        Connection = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag = canOpenDiag;
        _workspaceManager = workspaceManager;
        MultiNodeLinkage = multiNodeLinkage;
        TestMonitor = testMonitor;
        ModbusFrameMonitor = modbusFrameMonitor;
        SoftwareParams = softwareParams;
        Update = update;

        CanOpenDiag.ActiveNodeIdChanged += OnActiveNodeIdChanged;
        CanOpenDiag.NodeDiscovered += OnNodeDiscovered;
        CanOpenDiag.NodeOnlineStatusChanged += OnNodeOnlineStatusChanged;

        // 预填充 0-127 到字典用于查找，但 NodeOptions 只保留节点 0 和后续上线的节点
        for (int nodeId = 0; nodeId <= 127; nodeId++)
        {
            _nodeOptionsById[(byte)nodeId] = new NodeSelectOption((byte)nodeId);
        }

        NodeOptions.Add(_nodeOptionsById[0]);
        SelectNodeInternal(0);
    }

    private void OnNodeDiscovered(byte nodeId)
    {
        if (nodeId == 0)
            return;
        _workspaceManager.GetOrAdd(nodeId);
    }

    private void OnActiveNodeIdChanged(byte nodeId)
    {
        SelectNodeInternal(nodeId);
    }

    private void OnNodeOnlineStatusChanged(byte nodeId, bool isOnline)
    {
        if (nodeId == 0 || !_nodeOptionsById.TryGetValue(nodeId, out var option))
            return;

        if (option.IsOnline == isOnline)
            return;

        option.IsOnline = isOnline;

        if (isOnline)
        {
            if (!NodeOptions.Contains(option))
                NodeOptions.Add(option);
        }
        else
        {
            NodeOptions.Remove(option);
        }

        SortNodeOptions();

        if (IsCheckStationEnabled && isOnline)
        {
            CanOpenDiag.SendActivationCommand(nodeId);
            TryAutoSelectRecoveredNode(nodeId);
        }
    }

    partial void OnIsCheckStationEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CheckStationButtonText));
    }

    partial void OnSelectedNodeOptionChanged(NodeSelectOption? value)
    {
        if (_isSynchronizingSelection || value is null)
            return;

        CanOpenDiag.SyncActiveNode(value.NodeId);
        SelectedWorkspace = value.NodeId == 0
            ? null
            : _workspaceManager.GetOrAdd(value.NodeId);

        // 用户通过顶部节点下拉栏切换节点时，自动跳转到工作区页面
        if (value.NodeId != 0)
            CurrentView = ViewType.NodeWorkspace;
    }

    partial void OnSelectedWorkspaceChanged(NodeWorkspaceViewModel? value)
    {
        if (_lastActiveWorkspace is not null && !ReferenceEquals(_lastActiveWorkspace, value))
            _lastActiveWorkspace.TrendChart.SetUiActive(false);

        value?.Modbus.ReloadFromSettings();
        value?.TrendChart.SetUiActive(true);
        CanOpenDiag.BindTrendChart(value?.TrendChart);
        _lastActiveWorkspace = value;

        if (_isSynchronizingSelection || value is null)
            return;

        if (_nodeOptionsById.TryGetValue(value.NodeId, out var option)
            && option.IsOnline
            && !ReferenceEquals(SelectedNodeOption, option))
        {
            _isSynchronizingSelection = true;
            try
            {
                SelectedNodeOption = option;
            }
            finally
            {
                _isSynchronizingSelection = false;
            }
        }
    }

    private void SelectNodeInternal(byte nodeId)
    {
        if (!_nodeOptionsById.TryGetValue(nodeId, out var option))
            return;

        _isSynchronizingSelection = true;
        try
        {
            // 只选择下拉列表中存在的节点（在线节点或节点0）
            if (option.NodeId == 0 || option.IsOnline)
            {
                if (!ReferenceEquals(SelectedNodeOption, option))
                    SelectedNodeOption = option;
            }

            CanOpenDiag.SyncActiveNode(nodeId);
            SelectedWorkspace = nodeId == 0
                ? null
                : _workspaceManager.GetOrAdd(nodeId);
        }
        finally
        {
            _isSynchronizingSelection = false;
        }
    }

    private void SortNodeOptions()
    {
        var sorted = NodeOptions
            .OrderByDescending(x => x.IsOnline)
            .ThenBy(x => x.NodeId)
            .ToList();

        for (int targetIndex = 0; targetIndex < sorted.Count; targetIndex++)
        {
            var item = sorted[targetIndex];
            int currentIndex = NodeOptions.IndexOf(item);
            if (currentIndex != targetIndex)
                NodeOptions.Move(currentIndex, targetIndex);
        }
    }

    [RelayCommand]
    private void ToggleCheckStation()
    {
        if (!IsCheckStationEnabled && !Connection.IsConnected)
        {
            MessageBox.Show("请先连接CAN通信。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsCheckStationEnabled = !IsCheckStationEnabled;
        if (!IsCheckStationEnabled)
            return;

        ActivateAllOnlineNodes();
        SelectFirstOnlineNodeAsActive();
    }

    private void ActivateAllOnlineNodes()
    {
        foreach (var option in NodeOptions.Where(x => x.IsOnline && x.NodeId > 0))
            CanOpenDiag.SendActivationCommand(option.NodeId);
    }

    private void SelectFirstOnlineNodeAsActive()
    {
        var firstOnline = NodeOptions.FirstOrDefault(x => x.IsOnline && x.NodeId > 0);
        if (firstOnline is not null)
            SelectNodeInternal(firstOnline.NodeId);
    }

    private void TryAutoSelectRecoveredNode(byte nodeId)
    {
        if (!_nodeOptionsById.TryGetValue(nodeId, out var recoveredOption) || !recoveredOption.IsOnline)
            return;

        if (SelectedNodeOption is null || SelectedNodeOption.NodeId == 0 || !SelectedNodeOption.IsOnline)
        {
            SelectNodeInternal(nodeId);
            return;
        }

        if (SelectedWorkspace is null || !SelectedWorkspace.IsOnline)
            SelectNodeInternal(nodeId);
    }

    [RelayCommand]
    private void SwitchView(ViewType viewType)
    {
        CurrentView = viewType;
    }
}
