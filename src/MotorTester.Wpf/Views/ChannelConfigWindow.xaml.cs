using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class ChannelConfigWindow : Window
{
    public ChannelConfigWindow()
    {
        InitializeComponent();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
