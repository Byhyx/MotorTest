using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MotorTester.Core.TestSequence;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class TestSequenceView : UserControl
{
    public TestSequenceView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private TestSequenceViewModel? Vm => DataContext as TestSequenceViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
        {
            ModeComboBox.SelectedIndex = vm.SelectedMode switch
            {
                TestMode.Velocity => 0,
                TestMode.Position => 1,
                TestMode.Torque   => 2,
                TestMode.Eeprom   => 3,
                _                 => 0
            };
            vm.ConfigOperationCompleted -= OnConfigOperationCompleted;
            vm.ConfigOperationCompleted += OnConfigOperationCompleted;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            vm.ConfigOperationCompleted -= OnConfigOperationCompleted;
    }

    private void OnConfigOperationCompleted(string message)
    {
        MessageBox.Show(message, "配置操作", MessageBoxButton.OK,
            message.Contains("失败") ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is { } vm && ModeComboBox.SelectedItem is ComboBoxItem item)
        {
            vm.SelectedMode = item.Tag?.ToString() switch
            {
                "Velocity" => TestMode.Velocity,
                "Position" => TestMode.Position,
                "Torque"   => TestMode.Torque,
                "Eeprom"   => TestMode.Eeprom,
                _          => TestMode.Velocity
            };
        }
    }

    private void BrowseEepromCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;

        var dlg = new OpenFileDialog
        {
            Title = "选择 EEPROM 测试参数 CSV 文件",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"
        };
        if (!string.IsNullOrWhiteSpace(vm.EepromCsvPath))
        {
            try
            {
                var dir = Path.GetDirectoryName(vm.EepromCsvPath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    dlg.InitialDirectory = dir;
            }
            catch { }
        }

        if (dlg.ShowDialog() == true)
            vm.EepromCsvPath = dlg.FileName;
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title            = "导出耐久测试配置",
            Filter           = "YAML 配置文件|*.yaml",
            FileName         = "test_config.yaml",
            InitialDirectory = AppContext.BaseDirectory,
        };
        if (dlg.ShowDialog() == true)
            Vm?.ExportConfigCommand.Execute(dlg.FileName);
    }

    private void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title            = "导入耐久测试配置",
            Filter           = "YAML 配置文件|*.yaml|所有文件|*.*",
            InitialDirectory = AppContext.BaseDirectory,
        };
        if (dlg.ShowDialog() == true)
            Vm?.ImportConfigCommand.Execute(dlg.FileName);
    }

    private void BrowseLoadSequence_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title  = "选择负载序列 CSV 文件",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true && Vm is { } vm)
            vm.ModbusVm.LoadSequenceFileCommand.Execute(dlg.FileName);
    }

    private void ConfigureLoadSequence_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;

        var editorVm = new LoadSequenceConfigViewModel(
            vm.ModbusVm.GetLoadStepsSnapshot(),
            vm.ModbusVm.DynamometerSlaveId,
            vm.ModbusVm.DynamometerTorqueRegister);
        var window = new LoadSequenceConfigWindow(editorVm)
        {
            Owner = Window.GetWindow(this)
        };

        if (window.ShowDialog() == true)
            vm.ModbusVm.ApplyConfiguredLoadSteps(window.ResultSteps);
    }

    private void RecordToCsvCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not CheckBox checkBox)
            return;

        if (checkBox.IsChecked != true)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "选择或新建记录文件",
            Filter = "Excel 文件 (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            OverwritePrompt = false,
            FileName = $"test_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx",
        };

        if (!string.IsNullOrWhiteSpace(vm.RecordFilePath))
        {
            try
            {
                var dir = Path.GetDirectoryName(vm.RecordFilePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    dialog.InitialDirectory = dir;
                if (!string.IsNullOrWhiteSpace(vm.RecordFilePath))
                    dialog.FileName = Path.GetFileNameWithoutExtension(vm.RecordFilePath) + ".xlsx";
            }
            catch { }
        }

        if (dialog.ShowDialog() == true)
        {
            var selectedPath = dialog.FileName;

            // 选择已有文件时询问操作方式
            if (File.Exists(selectedPath))
            {
                var result = MessageBox.Show(
                    "所选文件已存在。\n\n[是] 追加数据到已有文件\n[否] 覆盖已有文件\n[取消] 不选择此文件",
                    "文件已存在",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (result == MessageBoxResult.Cancel)
                {
                    vm.IsRecordEnabled = false;
                    return;
                }
                if (result == MessageBoxResult.No)
                {
                    // 覆盖：删除旧文件及其分卷
                    TestDataRecorder.DeleteVolumeSeries(selectedPath);
                }
                // Yes = 追加：保留文件，recorder 自动加载已有数据
            }

            vm.RecordFilePath = selectedPath;
        }
        else
        {
            vm.IsRecordEnabled = false;
        }
    }

    private void RunLogBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        if (Vm?.AutoScrollLog == true)
            box.ScrollToEnd();
    }

}
