using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Trend;
using MotorTester.Wpf.ViewModels;
using System.Windows.Controls;
using System.Windows;

namespace MotorTester.Wpf.Views;

public partial class TrendChartView : UserControl
{
    private readonly ILogger<TrendChartView>? _logger;
    private PlotModel    _model    = new();
    private LinearAxis   _leftAxis = new();
    private LinearAxis   _rightAxis= new();
    private DateTimeAxis _timeAxis = new();

    private readonly Dictionary<TrendChannel, LineSeries>       _seriesMap  = new();
    private readonly Dictionary<TrendChannel, TrendChannelItem> _channelMap = new();

    // 预分配复用数组，避免每帧 new
    private const int RealtimePoints = 600;
    private readonly TrendPoint[]   _snapBuf = new TrendPoint[RealtimePoints];
    private readonly DataPoint[]    _dpBuf   = new DataPoint[RealtimePoints];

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

        try
        {
            _logger = ((App)Application.Current).Services.GetService(typeof(ILogger<TrendChartView>)) as ILogger<TrendChartView>;
        }
        catch { /* 日志服务不可用时继续运行 */ }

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
        // 跳帧保护：上一帧还在渲染，直接跳过
        if (_renderPending) return;
        if (Vm?.Buffer is null) return;

        _renderPending = true;
        try
        {
            // 每帧全量覆盖600点，消除 RemoveRange O(n) 内存移动
            bool needAxisReset = AutoFitBtn.IsChecked == true;
            double leftMin = double.MaxValue, leftMax = double.MinValue;
            double rightMin = double.MaxValue, rightMax = double.MinValue;

            foreach (var (ch, series) in _seriesMap)
            {
                var item = _channelMap[ch];
                series.IsVisible = item.IsVisible;

                if (!series.IsVisible) { series.Points.Clear(); continue; }

                int filled = Vm.Buffer.GetRecentSnapshotInto(ch, RealtimePoints, _snapBuf);
                if (filled == 0) continue;

                // 写入预分配 DataPoint 数组，同时计算统计
                double sMin = double.MaxValue, sMax = double.MinValue;
                for (int i = 0; i < filled; i++)
                {
                    double v = _snapBuf[i].Value;
                    _dpBuf[i] = new DataPoint(DateTimeAxis.ToDouble(_snapBuf[i].Time), v);
                    if (v < sMin) sMin = v;
                    if (v > sMax) sMax = v;
                }

                // 全量覆盖：Clear + AddRange，无内存移动
                series.Points.Clear();
                series.Points.AddRange(new ArraySegment<DataPoint>(_dpBuf, 0, filled));

                item.StatText = $"max {sMax:F2}  min {sMin:F2}";

                if (needAxisReset)
                {
                    if (item.RightAxis) { if (sMin < rightMin) rightMin = sMin; if (sMax > rightMax) rightMax = sMax; }
                    else                { if (sMin < leftMin)  leftMin  = sMin; if (sMax > leftMax)  leftMax  = sMax; }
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
        catch (Exception ex)
        {
            _logger?.LogError(ex, "TrendChart刷新异常");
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

    private void Channel_Changed(object sender, System.Windows.RoutedEventArgs e) => RefreshChart();
}
