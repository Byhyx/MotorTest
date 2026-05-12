using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MotorTester.Wpf.ViewModels;

public partial class FilterConfigViewModel : ObservableObject
{
    private readonly ObservableCollection<FilterRangeItem> _sourceRanges;
    private bool _sourceFilterEnabled;

    [ObservableProperty] private FilterRangeItem? _selectedItem;
    [ObservableProperty] private bool _isFilterEnabled;

    // 输入区绑定
    [ObservableProperty] private FilterMode _currentMode = FilterMode.ExplicitId;
    [ObservableProperty] private bool _isRangeMode;
    [ObservableProperty] private string _currentStartId = "000";
    [ObservableProperty] private string _currentEndId = "7FF";

    public ObservableCollection<FilterRangeItem> WorkingRanges { get; } = new();
    public event Action? ConfirmRequested;
    public event Action? CancelRequested;

    public FilterConfigViewModel(ObservableCollection<FilterRangeItem> sourceRanges, bool filterEnabled)
    {
        _sourceRanges = sourceRanges;
        _sourceFilterEnabled = filterEnabled;
        IsFilterEnabled = filterEnabled;
        IsRangeMode = CurrentMode == FilterMode.IdRange;

        // 深拷贝源列表作为工作副本
        foreach (var item in sourceRanges)
            WorkingRanges.Add(new FilterRangeItem
            {
                Mode = item.Mode,
                StartId = item.StartId,
                EndId = item.EndId,
            });
    }

    partial void OnCurrentModeChanged(FilterMode value)
    {
        IsRangeMode = value == FilterMode.IdRange;
    }

    [RelayCommand]
    private void AddItem()
    {
        try
        {
            // 验证起始ID格式
            var startId = CurrentStartId.Trim();
            _ = Convert.ToUInt32(startId, 16);

            // 标准明确ID：结束自动与起始一致
            var endId = CurrentMode == FilterMode.ExplicitId
                ? startId
                : CurrentEndId.Trim();

            if (CurrentMode == FilterMode.IdRange)
                _ = Convert.ToUInt32(endId, 16);

            WorkingRanges.Add(new FilterRangeItem
            {
                Mode = CurrentMode,
                StartId = startId,
                EndId = endId,
            });
        }
        catch { }
    }

    [RelayCommand]
    private void RemoveItem()
    {
        if (SelectedItem != null)
            WorkingRanges.Remove(SelectedItem);
    }

    [RelayCommand]
    private void Confirm()
    {
        // 将工作副本写回源列表
        _sourceRanges.Clear();
        foreach (var item in WorkingRanges)
        {
            _sourceRanges.Add(new FilterRangeItem
            {
                Mode = item.Mode,
                StartId = item.StartId,
                EndId = item.EndId,
            });
        }
        _sourceFilterEnabled = IsFilterEnabled;
        ConfirmRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        // 不写回，恢复源列表的原始状态
        CancelRequested?.Invoke();
    }

    public bool GetResultFilterEnabled() => _sourceFilterEnabled;
}
