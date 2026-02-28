using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanOpenDiagView : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public CanOpenDiagView()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel { RawFrameMonitor: var vm })
                vm.Flush();
        };
        _refreshTimer.Start();

        Loaded   += (_, _) => SubscribeExport();
        Unloaded += (_, _) => UnsubscribeExport();
    }

    private CanOpenDiagViewModel? DiagVm =>
        (DataContext as MainViewModel)?.CanOpenDiag;

    private void SubscribeExport()
    {
        if (DiagVm is { } vm) vm.ExportLogRequested -= OnExportLog;
        if (DiagVm is { } vm2) vm2.ExportLogRequested += OnExportLog;
    }

    private void UnsubscribeExport()
    {
        if (DiagVm is { } vm) vm.ExportLogRequested -= OnExportLog;
    }

    private static void OnExportLog(string text)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出监控日志",
            Filter = "文本文件|*.txt",
            FileName = $"monitor_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
        };
        if (dlg.ShowDialog() == true)
            File.WriteAllText(dlg.FileName, text);
    }
}
