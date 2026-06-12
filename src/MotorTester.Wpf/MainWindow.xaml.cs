using System.Text;
using System.IO;
using System.Diagnostics;
using System.Windows;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Services;
using MotorTester.Wpf.ViewModels;
using MotorTester.Wpf.Views;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Wpf;

public partial class MainWindow : Window
{
    private static readonly ISerializer YamlSerializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly MainViewModel _mainViewModel;
    private readonly FirmwareUpdateService _firmwareService;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICanBus _canBus;
    private readonly INmtService _nmtService;
    private readonly CommunicationConnectService _connectService;
    private readonly CanBaudRateDetectionService _baudRateDetectionService;

    public MainWindow(
        MainViewModel vm,
        FirmwareUpdateService firmwareService,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ICanBus canBus,
        INmtService nmtService,
        CommunicationConnectService connectService,
        CanBaudRateDetectionService baudRateDetectionService)
    {
        InitializeComponent();
        DataContext = vm;
        _mainViewModel = vm;
        _firmwareService = firmwareService;
        _settings = settings;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;
        _connectService = connectService;
        _baudRateDetectionService = baudRateDetectionService;

        vm.Connection.ImportConfigRequested -= OnImportConfigRequested;
        vm.Connection.ImportConfigRequested += OnImportConfigRequested;
        vm.Connection.ExportConfigRequested -= OnExportConfigRequested;
        vm.Connection.ExportConfigRequested += OnExportConfigRequested;
        vm.Connection.FirmwareUpdateRequested -= OnFirmwareUpdateRequested;
        vm.Connection.FirmwareUpdateRequested += OnFirmwareUpdateRequested;
    }

    private async void OnImportConfigRequested()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "YAML 配置文件|*.yaml;*.yml|所有文件|*.*",
            Title = "导入配置"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var yaml = await File.ReadAllTextAsync(dialog.FileName, Encoding.UTF8);
            var imported = YamlDeserializer.Deserialize<AppSettings>(yaml) ?? new AppSettings();
            ApplyImportedSettings(imported);
            foreach (var workspace in _mainViewModel.Workspaces)
                workspace.Modbus.ReloadFromSettings();
            await _settings.SaveAsync();
            MessageBox.Show("配置已导入并保存。部分页面可能需要重新打开后显示最新值。", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入配置失败: {ex.Message}", "导入失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnExportConfigRequested()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "YAML 配置文件|*.yaml|所有文件|*.*",
            Title = "导出配置",
            FileName = "motor_config.yaml"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var yaml = YamlSerializer.Serialize(_settings.Current);
            await File.WriteAllTextAsync(dialog.FileName, yaml, Encoding.UTF8);
            MessageBox.Show("配置已导出。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导出配置失败: {ex.Message}", "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenSoftwareParams_Click(object sender, RoutedEventArgs e)
    {
        var viewModel = new SoftwareParamsViewModel(_settings);
        var window = new SoftwareParamsWindow(viewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnFirmwareUpdateRequested()
    {
        var viewModel = new FirmwareUpdateViewModel(_firmwareService, _dispatcher, _canBus, _nmtService);
        foreach (var node in _mainViewModel.CanOpenDiag.NodeStates)
            viewModel.Nodes.Add(new NodeItem { NodeId = node.NodeId });

        var window = new FirmwareUpdateWindow { Owner = this, DataContext = viewModel };
        window.Closed += (_, _) => viewModel.Dispose();
        window.ShowDialog();
    }

    private void DetectCanBaudRate_Click(object sender, RoutedEventArgs e)
    {
        var viewModel = new CanBaudRateDetectViewModel(
            _mainViewModel.Connection,
            _connectService,
            _baudRateDetectionService);

        var window = new CanBaudRateDetectWindow(viewModel)
        {
            Owner = this
        };

        window.ShowDialog();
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

    private void ApplyImportedSettings(AppSettings imported)
    {
        _settings.Current.Connection = imported.Connection ?? new();
        _settings.Current.Protocol = imported.Protocol ?? new();
        _settings.Current.Mileage = imported.Mileage ?? new();
        _settings.Current.Peripheral = imported.Peripheral ?? new();
        _settings.Current.Ui = imported.Ui ?? new();
        _settings.Current.MotorControl = imported.MotorControl ?? new();
        _settings.Current.MultiNodeLinkage = imported.MultiNodeLinkage ?? new();
        _settings.Current.ProtocolTimings = imported.ProtocolTimings ?? new();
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
