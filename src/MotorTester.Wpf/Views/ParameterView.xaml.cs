using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;
using System.Windows.Controls;

namespace MotorTester.Wpf.Views;

public partial class ParameterView : UserControl
{
    public ParameterView() => InitializeComponent();

    private ParameterViewModel? Vm => DataContext as ParameterViewModel;

    private void ExportCsv_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "导出参数 CSV",
            Filter = "CSV 文件|*.csv",
            FileName = "parameters.csv"
        };
        if (dlg.ShowDialog() == true)
            Vm?.ExportCsvCommand.Execute(dlg.FileName);
    }

    private void ImportEds_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 EDS 文件",
            Filter = "EDS 文件|*.eds|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
            Vm?.ImportEdsCommand.Execute(dlg.FileName);
    }

    private async void DataGrid_CellEditEnding(object sender,
        DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (e.Row.Item is not ParameterItem item) return;
        if (e.EditingElement is not TextBox tb) return;
        if (Vm is null) return;

        await Vm.WriteItemAsync(item, tb.Text);
    }
}
