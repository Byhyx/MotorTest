using System.Windows;
using Microsoft.Win32;
using MotorTester.Core.TestSequence;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class LoadSequenceConfigWindow : Window
{
    public IReadOnlyList<LoadSequenceStep> ResultSteps { get; private set; } = [];

    public LoadSequenceConfigWindow(LoadSequenceConfigViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private LoadSequenceConfigViewModel? Vm => DataContext as LoadSequenceConfigViewModel;

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
            return;

        if (!Vm.TryBuildLoadSteps(out var steps, out var errorMessage))
        {
            MessageBox.Show(errorMessage, "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ResultSteps = steps;
        DialogResult = true;
        Close();
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "导出负载序列配置",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            FileName = $"load_sequence_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            InitialDirectory = AppContext.BaseDirectory,
        };

        if (dialog.ShowDialog() != true)
            return;

        if (!Vm.TryExportCsv(dialog.FileName, out var errorMessage))
        {
            MessageBox.Show(errorMessage, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        MessageBox.Show("负载序列已导出。", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
