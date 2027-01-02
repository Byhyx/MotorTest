using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MotorTester.Wpf.Views;

public partial class ParameterView : UserControl
{
    private bool _reselectCategory;

    public ParameterView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => _reselectCategory = true;
        CategoryTabs.ItemContainerGenerator.StatusChanged += OnCategoryContainersChanged;
    }

    private void OnCategoryContainersChanged(object? sender, EventArgs e)
    {
        if (!_reselectCategory ||
            CategoryTabs.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
            return;

        _reselectCategory = false;
        if (CategoryTabs.Items.Count == 0) return;

        // 切换节点时视图被复用，分类 TabControl 的 ItemsSource 换成新集合后
        // 选中项被清空且不会自动恢复，导致参数列表区域空白；重新选中合适分类刷新内容区。
        var targetIndex = Vm is { IsSearchActive: true } ? CategoryTabs.Items.Count - 1 : 0;
        if (CategoryTabs.SelectedIndex == targetIndex &&
            ReferenceEquals(CategoryTabs.SelectedItem, CategoryTabs.Items[targetIndex]) &&
            CategoryTabs.SelectedContent is not null)
            return;

        CategoryTabs.SelectedIndex = -1;
        CategoryTabs.SelectedIndex = targetIndex;
    }

    private ParameterViewModel? Vm => DataContext as ParameterViewModel;

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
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

    private void ImportEds_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 EDS 文件",
            Filter = "EDS 文件|*.eds|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
            Vm?.ImportEdsCommand.Execute(dlg.FileName);
    }

    private void ImportCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入参数 CSV（HJ14 格式）",
            Filter = "CSV 文件|*.csv|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
            Vm?.ImportCsvCommand.Execute(dlg.FileName);
    }

    private void PdoConfig_Click(object sender, RoutedEventArgs e)
    {
        Vm?.OpenPdoConfigCommand.Execute(null);
    }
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
            FindAncestor<DataGrid>(tb)?.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
            _ = Vm?.WriteItemAsync(item, text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.RollbackWrite();
            FindAncestor<DataGrid>(tb)?.CancelEdit();
            e.Handled = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    private void DataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;

        if (_enterCommitting)
        {
            _enterCommitting = false;
            return;
        }

        if (_cancellingEdit) return;

        if (e.Row.Item is ParameterItem item)
            item.RollbackWrite();

        _cancellingEdit = true;
        e.Cancel = true;
        _cancellingEdit = false;
    }
}

