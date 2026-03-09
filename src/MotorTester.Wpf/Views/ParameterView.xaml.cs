using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MotorTester.Wpf.Views;

public partial class ParameterView : UserControl
{
    public ParameterView() => InitializeComponent();

    private ParameterViewModel? Vm => DataContext as ParameterViewModel;

    // ── 导出 / 导入 ──────────────────────────────────────────

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "导出参数 CSV", Filter = "CSV 文件|*.csv", FileName = "parameters.csv" };
        if (dlg.ShowDialog() == true) Vm?.ExportCsvCommand.Execute(dlg.FileName);
    }

    private void ImportEds_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "导入 EDS 文件", Filter = "EDS 文件|*.eds|所有文件|*.*" };
        if (dlg.ShowDialog() == true) Vm?.ImportEdsCommand.Execute(dlg.FileName);
    }

    private void PdoConfig_Click(object sender, RoutedEventArgs e)
    {
        Vm?.OpenPdoConfigCommand.Execute(null);
    }

    // ── 单元格编辑：Enter 确认写入，Escape 取消 ─────────────

    // true 表示本次 CellEditEnding 是由 Enter 键主动触发，不应被拦截
    private bool _enterCommitting;
    private bool _cancellingEdit;

    private void EditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (tb.Tag is not ParameterItem item) return;

        if (e.Key == Key.Enter)
        {
            var text = tb.Text;
            _enterCommitting = true;
            ParamGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
            _ = Vm?.WriteItemAsync(item, text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.RollbackWrite();
            ParamGrid.CancelEdit();
            e.Handled = true;
        }
    }

    private void DataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;

        if (_enterCommitting)
        {
            _enterCommitting = false;
            return;
        }

        if (_cancellingEdit) return;   // 防止重入

        // 其他路径（点击其他行、Tab、失焦等）：取消并回滚
        if (e.Row.Item is ParameterItem item)
            item.RollbackWrite();

        _cancellingEdit = true;
        e.Cancel = true;
        _cancellingEdit = false;
    }
}
