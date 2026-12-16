using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CommunicationSettingsWindow : Window
{
    public CanBaudRateDetectViewModel BaudDetect { get; }

    public CommunicationSettingsWindow(CanBaudRateDetectViewModel baudDetect)
    {
        BaudDetect = baudDetect;
        InitializeComponent();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        BaudDetect.Dispose();
        base.OnClosed(e);
    }
}
