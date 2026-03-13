using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class MainViewModel : ObservableObject
{
    private readonly INodeWorkspaceManager _workspaceManager;

    public ConnectionViewModel Connection { get; }
    public RawFrameMonitorViewModel RawFrameMonitor { get; }
    public CanOpenDiagViewModel CanOpenDiag { get; }
    public MultiNodeLinkageViewModel MultiNodeLinkage { get; }

    public ObservableCollection<NodeWorkspaceViewModel> Workspaces => _workspaceManager.Workspaces;

    [ObservableProperty] private NodeWorkspaceViewModel? _selectedWorkspace;

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        INodeWorkspaceManager workspaceManager,
        MultiNodeLinkageViewModel multiNodeLinkage)
    {
        Connection = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag = canOpenDiag;
        _workspaceManager = workspaceManager;
        MultiNodeLinkage = multiNodeLinkage;

        CanOpenDiag.ActiveNodeIdChanged += OnActiveNodeIdChanged;
        CanOpenDiag.NodeDiscovered += OnNodeDiscovered;
    }

    private void OnNodeDiscovered(byte nodeId)
    {
        _workspaceManager.GetOrAdd(nodeId);
    }

    private void OnActiveNodeIdChanged(byte nodeId)
    {
        SelectedWorkspace = _workspaceManager.GetOrAdd(nodeId);
    }
}
