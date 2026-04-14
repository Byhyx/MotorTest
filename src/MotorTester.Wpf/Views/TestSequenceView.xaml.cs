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
                _          => TestMode.Velocity
            };
        }
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title            = "导出耐久测试配置",
            Filter           = "JSON 配置文件|*.json",
            FileName         = "test_config.json",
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
            Filter           = "JSON 配置文件|*.json|所有文件|*.*",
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

        var dialog = new OpenFolderDialog
        {
            Title = "选择记录目录"
        };

        if (!string.IsNullOrWhiteSpace(vm.RecordDirectory) && Directory.Exists(vm.RecordDirectory))
            dialog.InitialDirectory = vm.RecordDirectory;

        if (dialog.ShowDialog() == true)
        {
            vm.RecordDirectory = dialog.FolderName;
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

    private void RunLogBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Vm is { } vm)
            vm.AutoScrollLog = false;
    }
}
