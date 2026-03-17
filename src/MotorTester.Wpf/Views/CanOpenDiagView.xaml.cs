using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanOpenDiagView : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public CanOpenDiagView()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel { RawFrameMonitor: var vm })
            {
                vm.Flush();
                if (vm.AutoScroll && vm.Frames.Count > 0)
                    RawFrameDataGrid.ScrollIntoView(vm.Frames[^1]);
            }
        };
        _refreshTimer.Start();

        Loaded   += (_, _) => SubscribeEvents();
        Unloaded += (_, _) => UnsubscribeEvents();
    }

    private CanOpenDiagViewModel? DiagVm =>
        (DataContext as MainViewModel)?.CanOpenDiag;

    private RawFrameMonitorViewModel? RawFrameVm =>
        (DataContext as MainViewModel)?.RawFrameMonitor;

    private ConnectionViewModel? ConnectionVm =>
        (DataContext as MainViewModel)?.Connection;

    private void SubscribeEvents()
    {
        if (DiagVm is { } vm)
        {
            vm.ExportLogRequested -= OnExportLog;
            vm.ExportLogRequested += OnExportLog;
        }
        if (RawFrameVm is { } vm2)
        {
            vm2.SaveFileDialogRequested -= OnSaveFileDialogRequested;
            vm2.SaveFileDialogRequested += OnSaveFileDialogRequested;
            vm2.FilterConfigRequested -= OnFilterConfigRequested;
            vm2.FilterConfigRequested += OnFilterConfigRequested;
        }
        if (ConnectionVm is { } vm3)
        {
            vm3.ImportConfigRequested -= OnImportConfig;
            vm3.ImportConfigRequested += OnImportConfig;
            vm3.ExportConfigRequested -= OnExportConfig;
            vm3.ExportConfigRequested += OnExportConfig;
            vm3.CommunicationSettingsRequested -= OnCommunicationSettings;
            vm3.CommunicationSettingsRequested += OnCommunicationSettings;
        }
    }

    private void UnsubscribeEvents()
    {
        if (DiagVm is { } vm) vm.ExportLogRequested -= OnExportLog;
        if (RawFrameVm is { } vm2)
        {
            vm2.SaveFileDialogRequested -= OnSaveFileDialogRequested;
            vm2.FilterConfigRequested -= OnFilterConfigRequested;
        }
        if (ConnectionVm is { } vm3)
        {
            vm3.ImportConfigRequested -= OnImportConfig;
            vm3.ExportConfigRequested -= OnExportConfig;
            vm3.CommunicationSettingsRequested -= OnCommunicationSettings;
        }
    }

    private static void OnExportLog(string text)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出监控日志",
            Filter = "文本文件|*.txt",
            FileName = $"monitor_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };
        if (dlg.ShowDialog() == true)
            File.WriteAllText(dlg.FileName, text);
    }

    private void OnSaveFileDialogRequested()
    {
        var dlg = new SaveFileDialog
        {
            Title = "选择保存文件",
            Filter = "CSV文件|*.csv",
            FileName = $"raw_frames_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dlg.ShowDialog() == true)
            RawFrameVm?.SetSaveFilePath(dlg.FileName);
        else
            RawFrameVm?.SetSaveFilePath(null);
    }

    private void OnFilterConfigRequested()
    {
        if (RawFrameVm == null) return;
        var vm = new FilterConfigViewModel(RawFrameVm.FilterRanges);
        var window = new FilterConfigWindow(vm) { Owner = System.Windows.Window.GetWindow(this) };
        window.ShowDialog();
    }

    private static void OnImportConfig()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "YAML配置文件|*.yaml;*.yml|所有文件|*.*",
            Title = "导入配置文件"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var targetPath = Path.Combine(AppContext.BaseDirectory, "appsettings.yaml");
                File.Copy(dlg.FileName, targetPath, true);
                MessageBox.Show("配置导入成功，请重启应用使配置生效。", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导入失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private static void OnExportConfig()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "YAML配置文件|*.yaml|所有文件|*.*",
            FileName = "appsettings.yaml",
            Title = "导出配置文件"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                var sourcePath = Path.Combine(AppContext.BaseDirectory, "appsettings.yaml");
                File.Copy(sourcePath, dlg.FileName, true);
                MessageBox.Show("配置导出成功。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void OnCommunicationSettings()
    {
        var vm = ((App)Application.Current).Services.GetService(typeof(CommunicationSettingsViewModel)) as CommunicationSettingsViewModel;
        var window = new CommunicationSettingsWindow { DataContext = vm, Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void NodeStates_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && grid.SelectedItem is NodeStateItem item)
            DiagVm?.ActivateSingleMotorCommand.Execute(item.NodeId);
    }

    private void Button_Click(object sender, RoutedEventArgs e)
    {

    }
}
