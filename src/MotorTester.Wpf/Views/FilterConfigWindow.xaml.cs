using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class FilterConfigWindow : Window
{
    public FilterConfigWindow(FilterConfigViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += () => Close();
    }
}
