using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Trend;

namespace MotorTester.Wpf.ViewModels;

/// <summary>
/// 记录列表中一条采集记录（包装 TrendRecord）。
/// 名称/时长/点数在构造时冻结；IsSelected 受对比数量上限约束（超限回退）。
/// </summary>
public partial class TrendRecordItem : ObservableObject
{
    private readonly TrendChartViewModel _owner;

    /// <summary>曲线样式索引：0 实线 / 1 虚线 / 2 点划线 / 3 点线</summary>
    public int LineStyleIndex { get; }

    public TrendRecord Record { get; }

    public string Name => Record.Name;
    public bool IsAuto => Record.IsAuto;
    public string DurationText { get; }
    public string SampleCountText { get; }
    public string LineStyleText { get; }

    [ObservableProperty] private bool _isSelected;

    public IRelayCommand DeleteCommand { get; }

    public TrendRecordItem(TrendRecord record, int lineStyleIndex, TrendChartViewModel owner)
    {
        Record = record;
        _owner = owner;
        LineStyleIndex = Math.Abs(lineStyleIndex) % 4;
        LineStyleText = LineStyleIndex switch
        {
            0 => "实线",
            1 => "虚线",
            2 => "点划线",
            _ => "点线",
        };

        var duration = record.Duration < TimeSpan.Zero ? TimeSpan.Zero : record.Duration;
        DurationText = $"{(int)duration.TotalMinutes:00}:{duration.Seconds:00}.{duration.Milliseconds / 10:00}";
        SampleCountText = record.Truncated
            ? $"{record.SampleCount:N0} 点（已截断）"
            : $"{record.SampleCount:N0} 点";

        DeleteCommand = new RelayCommand(() => _owner.DeleteRecord(this));
    }

    partial void OnIsSelectedChanged(bool value)
    {
        // 勾选对比最多 4 条：超限时回退本次勾选并提示
        // （SelectedRecordCount 已包含本条，故用 > 判定；==4 时应允许）
        if (value && _owner.SelectedRecordCount > TrendChartViewModel.MaxComparisonCount)
        {
            SetProperty(ref _isSelected, false, nameof(IsSelected));
            _owner.RecordStatusText = $"对比最多勾选 {TrendChartViewModel.MaxComparisonCount} 条记录";
            return;
        }

        _owner.NotifyRecordsChanged();
    }
}
