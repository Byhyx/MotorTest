using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;

public enum FilterMode
{
    ExplicitId, // 标准明确ID
    IdRange,    // 标准ID组
}

public partial class FilterRangeItem : ObservableObject
{
    [ObservableProperty] private FilterMode _mode = FilterMode.ExplicitId;
    [ObservableProperty] private string _startId = "000";
    [ObservableProperty] private string _endId = "7FF";

    public string ModeName => Mode == FilterMode.ExplicitId ? "标准明确ID" : "标准ID组";

    public bool IsInRange(uint id)
    {
        try
        {
            uint start = Convert.ToUInt32(StartId.Trim(), 16);
            if (Mode == FilterMode.ExplicitId)
                return id == start;

            uint end = Convert.ToUInt32(EndId.Trim(), 16);
            return id >= start && id <= end;
        }
        catch { return false; }
    }
}
