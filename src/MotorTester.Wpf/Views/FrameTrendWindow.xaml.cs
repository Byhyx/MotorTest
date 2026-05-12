using Microsoft.Win32;
using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class FrameTrendWindow : Window
{
    private ChannelConfigWindow? _configWindow;

    private FrameTrendViewModel? Vm => DataContext as FrameTrendViewModel;

    public FrameTrendWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is FrameTrendViewModel oldVm)
            oldVm.ChannelConfigRequested -= OpenConfigWindow;

        if (e.NewValue is FrameTrendViewModel newVm)
            newVm.ChannelConfigRequested += OpenConfigWindow;
    }

    private void OpenConfigWindow()
    {
        if (_configWindow is { IsLoaded: true })
        {
            _configWindow.Activate();
            return;
        }

        _configWindow = new ChannelConfigWindow { DataContext = DataContext, Owner = this };
        _configWindow.Closed += (_, _) => _configWindow = null;
        _configWindow.Show();
    }

    private void ExportDecodedCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出解码点数据 CSV",
            Filter = "CSV 文件|*.csv",
            FileName = $"frame-trend-decoded-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };

        if (dlg.ShowDialog() == true)
            Vm?.ExportDecodedCsvCommand.Execute(dlg.FileName);
    }

    private void ExportCurveImage_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(
            this,
            "选择“是”导出当前视图，选择“否”导出全部已保留曲线数据。",
            "导出曲线图",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Cancel)
            return;

        var dlg = new SaveFileDialog
        {
            Title = "导出曲线图",
            Filter = "PNG 图片|*.png",
            FileName = $"frame-trend-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };

        if (dlg.ShowDialog() != true)
            return;

        if (result == MessageBoxResult.Yes)
            Vm?.ExportCurrentViewImageCommand.Execute(dlg.FileName);
        else
            Vm?.ExportAllDataImageCommand.Execute(dlg.FileName);
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        _configWindow?.Close();
        base.OnClosed(e);
    }
}
