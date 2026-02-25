using System.Windows;
using System.Windows.Controls;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanOpenDiagView : UserControl
{
    public CanOpenDiagView()
    {
        InitializeComponent();
    }

    // 快捷读取按钮：从 Tag 解析 "Index:Sub" 填入输入框并触发读取
    private void QuickRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split(':');
        if (parts.Length != 2) return;

        if (DataContext is not CanOpenDiagViewModel vm) return;
        vm.SdoIndex = parts[0];
        vm.SdoSub   = parts[1];
        vm.SdoReadCommand.Execute(null);
    }
}
