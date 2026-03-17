using System.Windows;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Wpf.ViewModels;
using MotorTester.Wpf.Views;

namespace MotorTester.Wpf;

public partial class MainWindow : Window
{
    private readonly MainViewModel _mainViewModel;
    private readonly FirmwareUpdateService _firmwareService;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICanBus _canBus;
    private readonly INmtService _nmtService;

    public MainWindow(MainViewModel vm, FirmwareUpdateService firmwareService, IUiDispatcher dispatcher, ICanBus canBus, INmtService nmtService)
    {
        InitializeComponent();
        DataContext = vm;
        _mainViewModel = vm;
        _firmwareService = firmwareService;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;

        vm.Connection.FirmwareUpdateRequested += OnFirmwareUpdateRequested;
    }

    private void OnFirmwareUpdateRequested()
    {
        var viewModel = new FirmwareUpdateViewModel(_firmwareService, _dispatcher, _canBus, _nmtService);
        foreach (var node in _mainViewModel.CanOpenDiag.NodeStates)
            viewModel.Nodes.Add(new NodeItem { NodeId = node.NodeId });

        var window = new FirmwareUpdateWindow { Owner = this, DataContext = viewModel };
        window.Closed += (s, e) => viewModel.Dispose();
        window.ShowDialog();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _mainViewModel.CanOpenDiag.Dispose();
        _mainViewModel.RawFrameMonitor.Dispose();
        foreach (var workspace in _mainViewModel.Workspaces)
            workspace.Dispose();
    }

    private void CanOpenDiagView_Loaded(object sender, RoutedEventArgs e)
    {

    }
}
