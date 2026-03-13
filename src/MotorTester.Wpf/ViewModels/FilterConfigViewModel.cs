using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MotorTester.Wpf.ViewModels;

public partial class FilterConfigViewModel : ObservableObject
{
    [ObservableProperty] private FilterRangeItem? _selectedRange;

    public ObservableCollection<FilterRangeItem> FilterRanges { get; }
    public event Action? CloseRequested;

    public FilterConfigViewModel(ObservableCollection<FilterRangeItem> filterRanges)
    {
        FilterRanges = filterRanges;
    }

    [RelayCommand]
    private void AddRange()
    {
        FilterRanges.Add(new FilterRangeItem());
    }

    [RelayCommand]
    private void RemoveRange()
    {
        if (SelectedRange != null)
            FilterRanges.Remove(SelectedRange);
    }

    [RelayCommand]
    private void ClearRanges()
    {
        FilterRanges.Clear();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}
