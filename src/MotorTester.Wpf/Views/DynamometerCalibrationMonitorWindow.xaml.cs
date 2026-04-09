using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class DynamometerCalibrationMonitorWindow : Window
{
    public DynamometerCalibrationMonitorWindow(DynamometerCalibrationMonitorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
