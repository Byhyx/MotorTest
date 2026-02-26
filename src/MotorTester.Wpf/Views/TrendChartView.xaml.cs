using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using MotorTester.Core.Trend;
using MotorTester.Wpf.ViewModels;
using System.Windows.Controls;

namespace MotorTester.Wpf.Views;

public partial class TrendChartView : UserControl
{
    private PlotModel    _model    = new();
    private LinearAxis   _leftAxis = new();
    private LinearAxis   _rightAxis= new();
    private DateTimeAxis _timeAxis = new();

    // 通道 → Series 缓存，避免每次 RefreshChart 做 LINQ 查找
    private readonly Dictionary<TrendChannel, LineSeries>      _seriesMap  = new();
    // 通道 → ChannelItem 缓存，避免 Channels.First() 线性查找
    private readonly Dictionary<TrendChannel, TrendChannelItem> _channelMap = new();

    private static readonly OxyColor[] Palette =
    [
        OxyColors.SteelBlue, OxyColors.OrangeRed, OxyColors.SeaGreen,
        OxyColors.Purple,    OxyColors.Goldenrod,  OxyColors.Teal,
        OxyColors.Crimson,   OxyColors.SlateGray,  OxyColors.DarkOrange,
    ];

    public TrendChartView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => OnVmChanged();
    }

    private TrendChartViewModel? Vm => DataContext as TrendChartViewModel;

    private void OnVmChanged()
    {
        if (Vm is null) return;
        Vm.ChartRefreshRequested += RefreshChart;
        BuildModel();
    }

    private void BuildModel()
    {
        _model = new PlotModel { Background = OxyColors.White };

        _timeAxis = new DateTimeAxis
        {
            Position           = AxisPosition.Bottom,
            StringFormat       = "HH:mm:ss",
            MajorGridlineStyle = LineStyle.Dot,
            MajorGridlineColor = OxyColor.FromArgb(60, 0, 0, 0),
        };
        _leftAxis = new LinearAxis
        {
            Position           = AxisPosition.Left,
            Key                = "Left",
            MajorGridlineStyle = LineStyle.Dot,
            MajorGridlineColor = OxyColor.FromArgb(40, 0, 0, 0),
        };
        _rightAxis = new LinearAxis
        {
            Position = AxisPosition.Right,
            Key      = "Right",
        };

        _model.Axes.Add(_timeAxis);
        _model.Axes.Add(_leftAxis);
        _model.Axes.Add(_rightAxis);

        RebuildSeries();
        PlotView.Model = _model;
    }

    private void RebuildSeries()
    {
        _model.Series.Clear();
        _seriesMap.Clear();
        _channelMap.Clear();
        if (Vm is null) return;

        int colorIdx = 0;
        foreach (var item in Vm.Channels)
        {
            var series = new LineSeries
            {
                Title               = $"{item.DisplayName} ({item.Unit})",
                Tag                 = item.Channel,
                Color               = Palette[colorIdx++ % Palette.Length],
                StrokeThickness     = 1.5,
                YAxisKey            = item.RightAxis ? "Right" : "Left",
                IsVisible           = item.IsVisible,
                TrackerFormatString = "{0}\n{2:HH:mm:ss.fff}\n{4:F2}",
            };
            _model.Series.Add(series);
            _seriesMap[item.Channel]  = series;
            _channelMap[item.Channel] = item;
        }
    }

    private void RefreshChart()
    {
        if (Vm?.Buffer is null) return;

        const int realtimePoints = 600;
        bool realtime = Vm.IsRealtimeMode;

        foreach (var (ch, series) in _seriesMap)
        {
            var item = _channelMap[ch];
            series.IsVisible = item.IsVisible;

            if (!series.IsVisible)
            {
                series.Points.Clear();
                continue;
            }

            TrendPoint[] pts = realtime
                ? Vm.Buffer.GetRecentSnapshot(ch, realtimePoints)
                : Subsample(Vm.Buffer.GetSnapshot(ch), realtimePoints);

            // 预分配 DataPoint 数组后整体替换，避免逐点 Add 触发多次内存分配
            var dp = new DataPoint[pts.Length];
            double min = double.MaxValue, max = double.MinValue, sum = 0;
            for (int i = 0; i < pts.Length; i++)
            {
                double v = pts[i].Value;
                dp[i] = new DataPoint(DateTimeAxis.ToDouble(pts[i].Time), v);
                if (v < min) min = v;
                if (v > max) max = v;
                sum += v;
            }
            item.StatText = pts.Length > 0
                ? $"max {max:F2}  min {min:F2}  avg {sum / pts.Length:F2}"
                : "";

            series.Points.Clear();
            series.Points.AddRange(dp);
        }

        if (AutoFitBtn.IsChecked == true)
            _model.ResetAllAxes();

        _model.InvalidatePlot(true);
    }

    private static TrendPoint[] Subsample(TrendPoint[] pts, int maxPoints)
    {
        if (pts.Length <= maxPoints) return pts;
        var result = new TrendPoint[maxPoints];
        double step = (pts.Length - 1.0) / (maxPoints - 1);
        for (int i = 0; i < maxPoints; i++)
            result[i] = pts[(int)Math.Round(i * step)];
        return result;
    }

    private void Channel_Changed(object sender, System.Windows.RoutedEventArgs e)
        => RefreshChart();
}
