using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MotorTester.Wpf.ViewModels;

public partial class PositionListViewModel : ObservableObject
{
    [ObservableProperty] private ObservableCollection<int> _positions;
    [ObservableProperty] private int _newPosition;

    public PositionListViewModel(ObservableCollection<int> positions)
    {
        _positions = positions;
    }

    [RelayCommand]
    private void Add()
    {
        Positions.Add(NewPosition);
        NewPosition = 0;
    }

    [RelayCommand]
    private void RemoveSelected(int? position)
    {
        if (position.HasValue)
            Positions.Remove(position.Value);
    }

    [RelayCommand]
    private void Clear()
    {
        Positions.Clear();
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            Title = "导入位置列表"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var lines = await File.ReadAllLinesAsync(dialog.FileName);
            Positions.Clear();
            foreach (var line in lines)
            {
                if (int.TryParse(line.Trim(), out int pos))
                    Positions.Add(pos);
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导入失败: {ex.Message}", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ExportAsync()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            Title = "导出位置列表",
            FileName = $"positions_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            await File.WriteAllLinesAsync(dialog.FileName, Positions.Select(p => p.ToString()));
            System.Windows.MessageBox.Show("导出成功", "提示", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"导出失败: {ex.Message}", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }
}
