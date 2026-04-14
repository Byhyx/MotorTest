using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanBaudRateDetectWindow : Window
{
    public CanBaudRateDetectWindow(CanBaudRateDetectViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is IDisposable disposable)
            disposable.Dispose();

        base.OnClosed(e);
    }
}
