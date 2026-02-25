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

    // JOG 正转：按下发速度，松开发停止
    private void JogForward_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm?.JogForwardCommand.Execute(null);
    }

    private void JogForward_MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm?.JogStopCommand.Execute(null);
    }

    // JOG 反转：按下发速度，松开发停止
    private void JogReverse_MouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm?.JogReverseCommand.Execute(null);
    }

    private void JogReverse_MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Vm?.JogStopCommand.Execute(null);
    }

    // 鼠标移出按钮时也停止（防止拖出后不松手）
    private void Jog_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            Vm?.JogStopCommand.Execute(null);
    }
}
