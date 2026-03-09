using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class PdoConfigDialog : Window
{
    public PdoConfigDialog()
    {
        InitializeComponent();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
