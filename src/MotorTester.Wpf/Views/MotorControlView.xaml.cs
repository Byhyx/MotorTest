using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class MotorControlView : UserControl
{
    public MotorControlView()
    {
        InitializeComponent();
        Loaded   += (_, _) => { if (Vm is { } vm) { vm.ExportLogRequested -= OnExportLog; vm.ExportLogRequested += OnExportLog; } };
        Unloaded += (_, _) => { if (Vm is { } vm) vm.ExportLogRequested -= OnExportLog; };
    }

    private MotorControlViewModel? Vm => DataContext as MotorControlViewModel;

    private static void OnExportLog(string text)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出操作日志",
            Filter = "文本文件|*.txt",
            FileName = $"motor_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };
        if (dlg.ShowDialog() == true)
            File.WriteAllText(dlg.FileName, text);
    }

    private void JogForward_MouseDown(object sender, MouseButtonEventArgs e) => Vm?.JogForwardCommand.Execute(null);
    private void JogForward_MouseUp(object sender, MouseButtonEventArgs e)   => Vm?.JogStopCommand.Execute(null);
    private void JogReverse_MouseDown(object sender, MouseButtonEventArgs e) => Vm?.JogReverseCommand.Execute(null);
    private void JogReverse_MouseUp(object sender, MouseButtonEventArgs e)   => Vm?.JogStopCommand.Execute(null);

    private void Jog_MouseLeave(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            Vm?.JogStopCommand.Execute(null);
    }
}
