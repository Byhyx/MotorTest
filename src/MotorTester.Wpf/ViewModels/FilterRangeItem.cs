using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;

public partial class FilterRangeItem : ObservableObject
{
    [ObservableProperty] private string _startId = "000";
    [ObservableProperty] private string _endId = "7FF";
    [ObservableProperty] private string _description = "";

    public bool IsInRange(uint id)
    {
        try
        {
            uint start = Convert.ToUInt32(StartId.Trim(), 16);
            uint end = Convert.ToUInt32(EndId.Trim(), 16);
            return id >= start && id <= end;
        }
        catch { return false; }
    }
}
