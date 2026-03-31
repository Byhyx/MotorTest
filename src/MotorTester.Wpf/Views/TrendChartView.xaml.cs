using System.Diagnostics;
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
    private PlotModel _model = new();
    private LinearAxis _leftAxis = new();
    private LinearAxis _rightAxis = new();
    private DateTimeAxis _timeAxis = new();

    private readonly Dictionary<TrendChannel, LineSeries> _seriesMap = new();
    private readonly Dictionary<TrendChannel, TrendChannelItem> _channelMap = new();
    private TrendChartViewModel? _boundVm;

    private TrendPoint[] _snapBuf = Array.Empty<TrendPoint>();
    private DataPoint[] _dpBuf = Array.Empty<DataPoint>();

    private bool _renderPending;
    private bool _suppressAutoFitOff;
    private DateTime _lastAxisFitUtc = DateTime.MinValue;
    private DateTime _lastStatUpdateUtc = DateTime.MinValue;
    private (double Min, double Max)? _leftDisplayRange;
    private (double Min, double Max)? _rightDisplayRange;

    private const double AxisExpandAlpha = 0.55;
    private const double AxisShrinkAlpha = 0.18;
    private const double AxisCenterAlpha = 0.35;
    private const double AxisCenterDeadbandRatio = 0.01;

    private static readonly OxyColor[] Palette =
    [
        OxyColors.SteelBlue, OxyColors.OrangeRed, OxyColors.SeaGreen,
        OxyColors.Purple, OxyColors.Goldenrod, OxyColors.Teal,
        OxyColors.Crimson, OxyColors.SlateGray, OxyColors.DarkOrange,
    ];

    public TrendChartView()
    {
        InitializeComponent();

        try
        {
            _logger = ((App)Application.Current).Services.GetService(typeof(ILogger<TrendChartView>)) as ILogger<TrendChartView>;
        }
        catch
        {
        }

        DataContextChanged += (_, _) => OnVmChanged();
        IsVisibleChanged += (_, _) => _boundVm?.SetUiActive(IsVisible);
        SetupPlotController();
    }

    private void SetupPlotController()
    {
        var controller = new PlotController();

        controller.UnbindMouseDown(OxyMouseButton.Left);
        controller.BindMouseDown(OxyMouseButton.Left, OxyPlot.PlotCommands.PanAt);
        controller.BindMouseWheel(OxyPlot.PlotCommands.ZoomWheel);
        controller.BindMouseDown(OxyMouseButton.Right, OxyPlot.PlotCommands.ZoomRectangle);

        PlotView.Controller = controller;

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
        _lastAxisFitUtc = DateTime.MinValue;
        _leftDisplayRange = null;
        _rightDisplayRange = null;

        _suppressAutoFitOff = true;
        RefreshChart();
        _suppressAutoFitOff = false;
    }

    private TrendChartViewModel? Vm => DataContext as TrendChartViewModel;

    private void OnVmChanged()
    {
        if (_boundVm is not null)
        {
            _boundVm.ChartRefreshRequested -= RefreshChart;
            _boundVm.SetUiActive(false);
        }

        _boundVm = Vm;
        if (_boundVm is null) return;

        _boundVm.ChartRefreshRequested -= RefreshChart;
        _boundVm.ChartRefreshRequested += RefreshChart;
        _boundVm.SetUiActive(IsVisible);
        BuildModel();
    }

    private void BuildModel()
    {
        _model = new PlotModel { Background = OxyColors.White };

        _timeAxis = new DateTimeAxis
        {
            Position = AxisPosition.Bottom,
            StringFormat = "HH:mm:ss",
            MajorGridlineStyle = LineStyle.Dot,
            MajorGridlineColor = OxyColor.FromArgb(60, 0, 0, 0),
        };

        _leftAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Key = "Left",
            MajorGridlineStyle = LineStyle.Dot,
            MajorGridlineColor = OxyColor.FromArgb(40, 0, 0, 0),
        };

        _rightAxis = new LinearAxis
        {
            Position = AxisPosition.Right,
            Key = "Right",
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
                Title = $"{item.DisplayName} ({item.Unit})",
                Tag = item.Channel,
                Color = Palette[colorIdx++ % Palette.Length],
                StrokeThickness = 1.5,
                YAxisKey = item.RightAxis ? "Right" : "Left",
                IsVisible = item.IsVisible,
                TrackerFormatString = "{0}\n{2:HH:mm:ss.fff}\n{4:F2}",
            };

            _model.Series.Add(series);
            _seriesMap[item.Channel] = series;
            _channelMap[item.Channel] = item;
        }
    }

    private int ResolveTargetPoints()
    {
        int maxPoints = Vm?.ChartMaxPoints ?? 600;
        double density = Vm?.ChartPointDensity ?? 1.3;
        double width = PlotView.ActualWidth;

        int pixelBased = width > 32
            ? (int)Math.Round(width * density)
            : maxPoints;

        return Math.Clamp(pixelBased, 120, maxPoints);
    }

    private void EnsurePointBuffers(int size)
    {
        if (_snapBuf.Length < size)
            _snapBuf = new TrendPoint[size];

        if (_dpBuf.Length < size)
            _dpBuf = new DataPoint[size];
    }

    private void RefreshChart()
    {
        if (_renderPending)
        {
            Vm?.ReportRenderResult(0, 0, 0, droppedFrame: true);
            return;
        }

        if (Vm?.Buffer is null) return;

        _renderPending = true;
        var sw = Stopwatch.StartNew();

        try
        {
            int targetPoints = ResolveTargetPoints();
            EnsurePointBuffers(targetPoints);

            bool needAxisReset = AutoFitBtn.IsChecked == true;
            bool updateStats = (DateTime.UtcNow - _lastStatUpdateUtc).TotalMilliseconds >= Vm.ChartStatIntervalMs;

            double leftMin = double.MaxValue;
            double leftMax = double.MinValue;
            double rightMin = double.MaxValue;
            double rightMax = double.MinValue;

            int visibleChannels = 0;
            int renderedPoints = 0;

            foreach (var (ch, series) in _seriesMap)
            {
                var item = _channelMap[ch];
                series.IsVisible = item.IsVisible;

                if (!series.IsVisible)
                {
                    if (series.Points.Count > 0) series.Points.Clear();
                    continue;
                }

                visibleChannels++;

                int filled = Vm.Buffer.GetRecentSnapshotInto(ch, targetPoints, _snapBuf);
                if (filled <= 0)
                {
                    if (series.Points.Count > 0) series.Points.Clear();
                    continue;
                }

                double sMin = double.MaxValue;
                double sMax = double.MinValue;

                for (int i = 0; i < filled; i++)
                {
                    double v = _snapBuf[i].Value;
                    _dpBuf[i] = new DataPoint(DateTimeAxis.ToDouble(_snapBuf[i].Time), v);
                    if (v < sMin) sMin = v;
                    if (v > sMax) sMax = v;
                }

                series.Points.Clear();
                series.Points.AddRange(new ArraySegment<DataPoint>(_dpBuf, 0, filled));
                renderedPoints += filled;

                if (updateStats)
                    item.StatText = $"max {sMax:F2}  min {sMin:F2}";

                if (needAxisReset)
                {
                    if (item.RightAxis)
                    {
                        if (sMin < rightMin) rightMin = sMin;
                        if (sMax > rightMax) rightMax = sMax;
                    }
                    else
                    {
                        if (sMin < leftMin) leftMin = sMin;
                        if (sMax > leftMax) leftMax = sMax;
                    }
                }
            }

            if (updateStats)
                _lastStatUpdateUtc = DateTime.UtcNow;

            if (needAxisReset && (DateTime.UtcNow - _lastAxisFitUtc).TotalMilliseconds >= Vm.ChartAutoFitIntervalMs)
            {
                _suppressAutoFitOff = true;
                if (leftMin <= leftMax) SmoothApplyAxisRange(_leftAxis, leftMin, leftMax, ref _leftDisplayRange);
                if (rightMin <= rightMax) SmoothApplyAxisRange(_rightAxis, rightMin, rightMax, ref _rightDisplayRange);
                if (_seriesMap.Values.FirstOrDefault(s => s.IsVisible && s.Points.Count > 1) is { } anySeries)
                    _timeAxis.Zoom(anySeries.Points[0].X, anySeries.Points[^1].X);
                _lastAxisFitUtc = DateTime.UtcNow;

                _suppressAutoFitOff = false;
            }

            _model.InvalidatePlot(false);

            sw.Stop();
            Vm.ReportRenderResult(sw.Elapsed.TotalMilliseconds, visibleChannels, renderedPoints);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "TrendChart refresh exception");
        }
        finally
        {
            _renderPending = false;
        }
    }

    private static bool SmoothApplyAxisRange(LinearAxis axis, double rawMin, double rawMax, ref (double Min, double Max)? displayRange)
    {
        if (rawMin > rawMax) return false;

        double targetPad = (rawMax - rawMin) * 0.05;
        if (targetPad < 0.1) targetPad = 0.1;

        double targetMin = rawMin - targetPad;
        double targetMax = rawMax + targetPad;

        if (!displayRange.HasValue)
        {
            axis.Zoom(targetMin, targetMax);
            displayRange = (targetMin, targetMax);
            return true;
        }

        var current = displayRange.Value;
        double currentSpan = Math.Max(1e-6, current.Max - current.Min);
        double targetSpan = Math.Max(1e-6, targetMax - targetMin);

        double spanAlpha = targetSpan > currentSpan ? AxisExpandAlpha : AxisShrinkAlpha;
        double nextSpan = Lerp(currentSpan, targetSpan, spanAlpha);

        double currentCenter = (current.Min + current.Max) * 0.5;
        double targetCenter = (targetMin + targetMax) * 0.5;
        double deadband = currentSpan * AxisCenterDeadbandRatio;
        double nextCenter = Math.Abs(targetCenter - currentCenter) <= deadband
            ? currentCenter
            : Lerp(currentCenter, targetCenter, AxisCenterAlpha);

        double nextMin = nextCenter - nextSpan * 0.5;
        double nextMax = nextCenter + nextSpan * 0.5;

        axis.Zoom(nextMin, nextMax);
        displayRange = (nextMin, nextMax);
        return true;
    }

    private static double Lerp(double from, double to, double alpha)
        => from + (to - from) * Math.Clamp(alpha, 0.0, 1.0);

    private static void ApplyAxisRange(LinearAxis axis, double min, double max)
    {
        if (min > max) return;
        double pad = (max - min) * 0.05;
        if (pad < 0.1) pad = 0.1;
        axis.Zoom(min - pad, max + pad);
    }

    private void Channel_Changed(object sender, RoutedEventArgs e) => RefreshChart();
}
