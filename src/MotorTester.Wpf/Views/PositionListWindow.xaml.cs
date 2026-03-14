using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class PositionListWindow : Window
{
    public PositionListWindow()
    {
        InitializeComponent();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
