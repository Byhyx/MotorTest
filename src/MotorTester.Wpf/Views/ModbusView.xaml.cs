using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;
using System.Windows.Controls;

namespace MotorTester.Wpf.Views;

public partial class ModbusView : UserControl
{
    public ModbusView()
    {
        InitializeComponent();
    }

    private void BrowseLoadSequence_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title  = "选择负载序列 CSV 文件",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true && DataContext is ModbusViewModel vm)
            vm.LoadSequenceFileCommand.Execute(dlg.FileName);
    }
}
