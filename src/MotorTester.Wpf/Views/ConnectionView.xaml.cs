using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class ConnectionView : UserControl
{
    public ConnectionView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionViewModel vm)
        {
            vm.ImportConfigRequested -= OnImportConfig;
            vm.ImportConfigRequested += OnImportConfig;
            vm.ExportConfigRequested -= OnExportConfig;
            vm.ExportConfigRequested += OnExportConfig;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ConnectionViewModel vm)
        {
            vm.ImportConfigRequested -= OnImportConfig;
            vm.ExportConfigRequested -= OnExportConfig;
        }
    }

    private void OnImportConfig()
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

    private void OnExportConfig()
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
}
