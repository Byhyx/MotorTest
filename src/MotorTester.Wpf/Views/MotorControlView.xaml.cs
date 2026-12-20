using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class MotorControlView : UserControl
{
    public MotorControlView()
    {
        InitializeComponent();
    }

    private MotorControlViewModel? Vm => DataContext as MotorControlViewModel;

    private void JogForward_MouseDown(object sender, MouseButtonEventArgs e) => Vm?.JogForwardCommand.Execute(null);
    private void JogForward_MouseUp(object sender, MouseButtonEventArgs e)   => Vm?.JogStopCommand.Execute(null);
    private void JogReverse_MouseDown(object sender, MouseButtonEventArgs e) => Vm?.JogReverseCommand.Execute(null);
    private void JogReverse_MouseUp(object sender, MouseButtonEventArgs e)   => Vm?.JogStopCommand.Execute(null);

    private void Jog_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            Vm?.JogStopCommand.Execute(null);
    }

    private async void ZeroBySdo_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;

        if (Vm.IsZeroPasswordVerifiedInSession)
        {
            await Vm.ZeroBySdoWithPasswordAsync(string.Empty);
            return;
        }

        var dlg = new PasswordPromptWindow("请输入找零密码")
        {
            Owner = Window.GetWindow(this)
        };

        if (dlg.ShowDialog() != true)
            return;

        await Vm.ZeroBySdoWithPasswordAsync(dlg.PasswordText);
    }
}
