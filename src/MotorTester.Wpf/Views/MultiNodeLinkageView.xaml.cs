using System.Windows.Controls;
using System.Windows.Input;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class MultiNodeLinkageView : UserControl
{
    public MultiNodeLinkageView()
    {
        InitializeComponent();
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
