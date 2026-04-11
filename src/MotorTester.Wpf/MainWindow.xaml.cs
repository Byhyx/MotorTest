using System.Text;
using System.IO;
using System.Windows;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Core.Settings;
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

    public MainWindow(
        MainViewModel vm,
        FirmwareUpdateService firmwareService,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ICanBus canBus,
        INmtService nmtService)
    {
        InitializeComponent();
        DataContext = vm;
        _mainViewModel = vm;
        _firmwareService = firmwareService;
        _settings = settings;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;

        vm.Connection.ImportConfigRequested += OnImportConfigRequested;
        vm.Connection.ExportConfigRequested += OnExportConfigRequested;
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

    private void OnFirmwareUpdateRequested()
    {
        var viewModel = new FirmwareUpdateViewModel(_firmwareService, _dispatcher, _canBus, _nmtService);
        foreach (var node in _mainViewModel.CanOpenDiag.NodeStates)
            viewModel.Nodes.Add(new NodeItem { NodeId = node.NodeId });

        var window = new FirmwareUpdateWindow { Owner = this, DataContext = viewModel };
        window.Closed += (_, _) => viewModel.Dispose();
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

    private void ApplyImportedSettings(AppSettings imported)
    {
        _settings.Current.Connection = imported.Connection ?? new();
        _settings.Current.Protocol = imported.Protocol ?? new();
        _settings.Current.Mileage = imported.Mileage ?? new();
        _settings.Current.TestSequence = imported.TestSequence ?? new();
        _settings.Current.Peripheral = imported.Peripheral ?? new();
        _settings.Current.Ui = imported.Ui ?? new();
        _settings.Current.MotorControl = imported.MotorControl ?? new();
        _settings.Current.PowerCycle = imported.PowerCycle ?? new();
        _settings.Current.MultiNodeLinkage = imported.MultiNodeLinkage ?? new();
        _settings.Current.ProtocolTimings = imported.ProtocolTimings ?? new();
    }
}
