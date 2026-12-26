using System.IO;
using System.Diagnostics;
using System.Windows;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Core.Parameters;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Services;
using MotorTester.Wpf.ViewModels;
using MotorTester.Wpf.Views;

namespace MotorTester.Wpf;

public partial class MainWindow : Window
{
    private readonly MainViewModel _mainViewModel;
    private readonly FirmwareUpdateService _firmwareService;
    private readonly MotorParamImportService _paramImportService;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICanBus _canBus;
    private readonly INmtService _nmtService;
    private readonly INodeWorkspaceManager _workspaceManager;
    private readonly ICanTrafficGate _canTrafficGate;
    private bool _firmwareUpgradeOpening;

    public MainWindow(
        MainViewModel vm,
        FirmwareUpdateService firmwareService,
        MotorParamImportService paramImportService,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ICanBus canBus,
        INmtService nmtService,
        INodeWorkspaceManager workspaceManager,
        ICanTrafficGate canTrafficGate)
    {
        InitializeComponent();
        DataContext = vm;
        _mainViewModel = vm;
        _firmwareService = firmwareService;
        _paramImportService = paramImportService;
        _settings = settings;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;
        _workspaceManager = workspaceManager;
        _canTrafficGate = canTrafficGate;

        vm.Connection.FirmwareUpdateRequested -= OnFirmwareUpdateRequested;
        vm.Connection.FirmwareUpdateRequested += OnFirmwareUpdateRequested;
    }

    private async void OnFirmwareUpdateRequested()
    {
        if (_firmwareUpgradeOpening)
            return;

        _firmwareUpgradeOpening = true;
        try
        {
            // 进入固件升级前先停止所有正在运行的测试/往复任务，避免后台继续操作电机。
            try
            {
                _mainViewModel.MultiNodeLinkage.StopPositionSequenceCommand.Execute(null);
                await _workspaceManager.StopAllAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "进入固件升级前停止活动任务失败");
            }

            // 固件升级期间暂停所有其他 CAN 数据读写；退出窗口后自动恢复。
            using var trafficScope = _canTrafficGate.PauseForFirmwareUpgrade();

            var viewModel = new FirmwareUpdateViewModel(_firmwareService, _paramImportService, _dispatcher, _canBus, _nmtService, _settings);
            foreach (var node in _mainViewModel.CanOpenDiag.NodeStates)
                viewModel.AddNode(node.NodeId);

            var window = new FirmwareUpdateWindow { Owner = this, DataContext = viewModel };
            window.Closed += (_, _) => viewModel.Dispose();
            window.ShowDialog();
        }
        finally
        {
            _firmwareUpgradeOpening = false;
        }
    }

    private async void FirmwareVersion_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_mainViewModel.SelectedWorkspace?.MotorControl is { } motorControl)
            await motorControl.RefreshFirmwareVersionAsync();
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await _mainViewModel.Update.CheckManuallyAsync(this);
    }

    private void OpenUserManual_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var manualPath = ResolveUserManualPath();
            if (string.IsNullOrWhiteSpace(manualPath))
            {
                MessageBox.Show("未找到使用说明书.html，请先执行 publish.bat 生成发布文件。", "打开说明书失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = manualPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"打开使用说明失败: {ex.Message}", "打开说明书失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _mainViewModel.CanOpenDiag.Dispose();
        _mainViewModel.RawFrameMonitor.Dispose();
        foreach (var workspace in _mainViewModel.Workspaces)
            workspace.Dispose();
    }

    private static string? ResolveUserManualPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "使用说明书.html"),
            Path.Combine(baseDir, "docs", "使用说明书.html"),
        };

        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            candidates.Add(Path.Combine(dir.FullName, "docs", "使用说明书.html"));
            dir = dir.Parent;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate))
                continue;
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
