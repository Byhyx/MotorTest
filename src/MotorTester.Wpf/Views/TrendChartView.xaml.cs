using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;
using MotorTester.Core.Trend;
using MotorTester.Wpf.ViewModels;
using System.Windows.Controls;
using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class TrendChartView : UserControl
{
    private PlotModel    _model    = new();
    private LinearAxis   _leftAxis = new();
    private LinearAxis   _rightAxis= new();
    private DateTimeAxis _timeAxis = new();

    private readonly Dictionary<TrendChannel, LineSeries>       _seriesMap  = new();
    private readonly Dictionary<TrendChannel, TrendChannelItem> _channelMap = new();

    // 增量追加：记录每个通道上次已写入 Series.Points 的点数
    private readonly Dictionary<TrendChannel, int> _lastWrittenCount = new();

    // 预分配复用数组，避免每帧 new TrendPoint[]
    private const int RealtimePoints = 600;
    private readonly TrendPoint[] _snapBuf = new TrendPoint[RealtimePoints];

    // 跳帧保护：上一帧渲染未完成时跳过
    private bool _renderPending;

    // 自适应模式写入轴范围时屏蔽用户交互检测
    private bool _suppressAutoFitOff;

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
        SetupPlotController();
    }

    private void SetupPlotController()
    {
        var controller = new PlotController();

        // 左键拖动平移
        controller.UnbindMouseDown(OxyMouseButton.Left);
        controller.BindMouseDown(OxyMouseButton.Left, OxyPlot.PlotCommands.PanAt);

        // 滚轮缩放
        controller.BindMouseWheel(OxyPlot.PlotCommands.ZoomWheel);

        // 右键框选缩放
        controller.BindMouseDown(OxyMouseButton.Right, OxyPlot.PlotCommands.ZoomRectangle);

        PlotView.Controller = controller;

        // 用户拖动/缩放时自动关闭自适应（监听 PlotView 鼠标事件）
        PlotView.PreviewMouseDown += OnPlotMouseDown;
        PlotView.PreviewMouseWheel += OnPlotMouseWheel;
    }

    private void OnPlotMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_suppressAutoFitOff) return;
        if (AutoFitBtn.IsChecked == true)
            AutoFitBtn.IsChecked = false;
    }

    private void OnPlotMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (_suppressAutoFitOff) return;
        if (AutoFitBtn.IsChecked == true)
            AutoFitBtn.IsChecked = false;
    }

    private void AutoFitBtn_Checked(object sender, RoutedEventArgs e)
    {
        _suppressAutoFitOff = true;
        RefreshChart();
        _suppressAutoFitOff = false;
    }

    private TrendChartViewModel? Vm => DataContext as TrendChartViewModel;

    private void OnVmChanged()
    {
        if (Vm is null) return;
        Vm.ChartRefreshRequested -= RefreshChart;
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
        _lastWrittenCount.Clear();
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
            _lastWrittenCount[item.Channel] = 0;
        }
    }

    private void RefreshChart()
    {
        // 跳帧保护：上一帧还在渲染，直接跳过
        if (_renderPending) return;
        if (Vm?.Buffer is null) return;

        _renderPending = true;
        try
        {
            bool realtime = Vm.IsRealtimeMode;

            // 全程模式：走旧的全量重建路径（数据量大但触发频率低）
            if (!realtime)
            {
                RefreshFullMode();
                return;
            }

            // 实时模式：增量追加
            bool needAxisReset = AutoFitBtn.IsChecked == true;
            double leftMin = double.MaxValue, leftMax = double.MinValue;
            double rightMin = double.MaxValue, rightMax = double.MinValue;

            foreach (var (ch, series) in _seriesMap)
            {
                var item = _channelMap[ch];
                series.IsVisible = item.IsVisible;

                if (!series.IsVisible)
                {
                    if (series.Points.Count > 0)
                    {
                        series.Points.Clear();
                        _lastWrittenCount[ch] = 0;
                    }
                    continue;
                }

                int filled = Vm.Buffer.GetRecentSnapshotInto(ch, RealtimePoints, _snapBuf);

                // 窗口滑动（缓冲满后旧点被挤出）：Series 点数多于新快照，需整体重建
                if (series.Points.Count > filled)
                {
                    series.Points.Clear();
                    _lastWrittenCount[ch] = 0;
                }

                int lastCount = _lastWrittenCount[ch];
                int newCount  = filled - lastCount;

                // 统计用（全量扫描一次，顺带追加）
                double min = double.MaxValue, max = double.MinValue, sum = 0;

                // 追加新增点
                for (int i = lastCount; i < filled; i++)
                {
                    double v = _snapBuf[i].Value;
                    series.Points.Add(new DataPoint(
                        DateTimeAxis.ToDouble(_snapBuf[i].Time), v));
                }

                // 统计当前窗口内所有点（用于 StatText）
                foreach (var dp in series.Points)
                {
                    double v = dp.Y;
                    if (v < min) min = v;
                    if (v > max) max = v;
                    sum += v;
                }

                _lastWrittenCount[ch] = filled;

                int total = series.Points.Count;
                item.StatText = total > 0
                    ? $"max {max:F2}  min {min:F2}  avg {sum / total:F2}"
                    : "";

                // 收集轴范围（仅可见通道）
                if (needAxisReset && total > 0)
                {
                    if (item.RightAxis)
                    {
                        if (min < rightMin) rightMin = min;
                        if (max > rightMax) rightMax = max;
                    }
                    else
                    {
                        if (min < leftMin) leftMin = min;
                        if (max > leftMax) leftMax = max;
                    }
                }
            }

            // 自适应轴范围：用收集到的 min/max 直接设置，避免 ResetAllAxes 全量扫描
            if (needAxisReset)
            {
                _suppressAutoFitOff = true;
                ApplyAxisRange(_leftAxis,  leftMin,  leftMax);
                ApplyAxisRange(_rightAxis, rightMin, rightMax);
                // 时间轴跟随最新点，用 Zoom() 强制解锁用户交互后的锁定状态
                if (_seriesMap.Values.FirstOrDefault(s => s.IsVisible && s.Points.Count > 0)
                    is { } anySeries)
                {
                    double tMin = anySeries.Points[0].X;
                    double tMax = anySeries.Points[^1].X;
                    _timeAxis.Zoom(tMin, tMax);
                }
                _suppressAutoFitOff = false;
            }

            // false = 标记脏，由 WPF 渲染帧合并处理，不强制同步渲染
            _model.InvalidatePlot(false);
        }
        finally
        {
            _renderPending = false;
        }
    }

    private static void ApplyAxisRange(LinearAxis axis, double min, double max)
    {
        if (min > max) return;
        double pad = (max - min) * 0.05;
        if (pad < 0.1) pad = 0.1;
        axis.Zoom(min - pad, max + pad);
    }

    private void RefreshFullMode()
    {
        // 全程模式：全量重建，但用预分配 + AddRange 减少分配次数
        foreach (var (ch, series) in _seriesMap)
        {
            var item = _channelMap[ch];
            series.IsVisible = item.IsVisible;

            if (!series.IsVisible) { series.Points.Clear(); continue; }

            TrendPoint[] pts = Subsample(Vm!.Buffer!.GetSnapshot(ch), RealtimePoints);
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
            _lastWrittenCount[ch] = 0;
        }

        if (AutoFitBtn.IsChecked == true) _model.ResetAllAxes();
        _model.InvalidatePlot(false);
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
    {
        // 通道可见性变化时重置增量计数，强制下次全量重建该通道
        foreach (var ch in _lastWrittenCount.Keys.ToList())
            _lastWrittenCount[ch] = 0;
        RefreshChart();
    }
}
