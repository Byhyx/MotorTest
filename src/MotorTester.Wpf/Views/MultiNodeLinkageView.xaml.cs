using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class MultiNodeLinkageView : UserControl
{
    public MultiNodeLinkageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MultiNodeLinkageViewModel)
            return;

        var mainVm = DataContext as MainViewModel
                     ?? Window.GetWindow(this)?.DataContext as MainViewModel;
        if (mainVm?.MultiNodeLinkage is { } vm)
            DataContext = vm;
    }

    private void JogForward_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MultiNodeLinkageViewModel vm)
            vm.JogForwardCommand.Execute(null);
    }

    private void JogReverse_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MultiNodeLinkageViewModel vm)
            vm.JogReverseCommand.Execute(null);
    }

    private void Jog_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MultiNodeLinkageViewModel vm)
            vm.JogStopCommand.Execute(null);
    }
}
