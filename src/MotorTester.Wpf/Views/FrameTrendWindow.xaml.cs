using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class FrameTrendWindow : Window
{
    public FrameTrendWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
