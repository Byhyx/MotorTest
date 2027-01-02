using System.ComponentModel;
using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class ZeroAllWindow : Window
{
    public ZeroAllWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is ZeroAllViewModel { IsBusy: true })
        {
            e.Cancel = true;
            MessageBox.Show(this, "正在记录零点，请等待完成后再关闭。", "记录全部零点",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as ZeroAllViewModel)?.Dispose();
        base.OnClosed(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
