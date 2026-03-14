using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class CommunicationSettingsWindow : Window
{
    public CommunicationSettingsWindow()
    {
        InitializeComponent();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
