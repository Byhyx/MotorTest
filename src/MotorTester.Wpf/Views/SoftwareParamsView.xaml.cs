using System.Windows;
using System.Windows.Controls;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class SoftwareParamsView : UserControl
{
    public SoftwareParamsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SoftwareParamsViewModel)
            return;

        var mainVm = DataContext as MainViewModel
                     ?? Window.GetWindow(this)?.DataContext as MainViewModel;
        if (mainVm?.SoftwareParams is { } vm)
            DataContext = vm;
    }
}
