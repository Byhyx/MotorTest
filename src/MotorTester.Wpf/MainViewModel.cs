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

    public ObservableCollection<NodeWorkspaceViewModel> Workspaces => _workspaceManager.Workspaces;

    [ObservableProperty] private NodeWorkspaceViewModel? _selectedWorkspace;

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        INodeWorkspaceManager workspaceManager)
    {
        Connection = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag = canOpenDiag;
        _workspaceManager = workspaceManager;

        CanOpenDiag.ActiveNodeIdChanged += OnActiveNodeIdChanged;
        CanOpenDiag.NodeDiscovered += OnNodeDiscovered;

        SelectedWorkspace = _workspaceManager.GetOrAdd(1);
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
