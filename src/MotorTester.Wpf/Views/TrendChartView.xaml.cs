using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Trend;
using MotorTester.Wpf.ViewModels;
using OxyPlot;
using OxyPlot.Annotations;
using OxyPlot.Axes;
using OxyPlot.Series;
using OxyPlot.Wpf;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MotorTester.Wpf.Views;

public partial class TrendChartView : UserControl
{
    private readonly ILogger<TrendChartView>? _logger;
    private PlotModel _model = new();
    private LinearAxis _leftAxis = new();
    private LinearAxis _rightAxis = new();
    private DateTimeAxis _timeAxis = new();
    private LineAnnotation _cursorLineX = new();
    private LineAnnotation _cursorLineY = new();

    private readonly Dictionary<TrendChannel, LineSeries> _seriesMap = new();
    private readonly Dictionary<TrendChannel, TrendChannelItem> _channelMap = new();
    private TrendChartViewModel? _boundVm;

    private TrendPoint[] _snapBuf = Array.Empty<TrendPoint>();
    private DataPoint[] _dpBuf = Array.Empty<DataPoint>();
    private readonly Dictionary<TrendChannel, DateTime> _lastRenderedTime = new();
    private readonly List<DataPoint> _newPointsReuse = new(256);

    private bool _renderPending;
    private bool _renderScheduled;
    private bool _suppressAutoFitOff;
    private bool _anyDataChanged;
    private bool _cursorRulerShown;
    private DateTime _lastAxisFitUtc = DateTime.MinValue;
    private DateTime _lastStatUpdateUtc = DateTime.MinValue;
    private (double Min, double Max)? _leftDisplayRange;
    private (double Min, double Max)? _rightDisplayRange;

    private const double AxisExpandAlpha = 0.55;
    private const double AxisShrinkAlpha = 0.18;
    private const double AxisCenterAlpha = 0.35;
    private const double AxisCenterDeadbandRatio = 0.01;
    private const double EmaAlpha = 0.2;
    private const int MinDecimationWidth = 200;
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
        controller.BindMouseDown(OxyMouseButton.Middle, OxyPlot.PlotCommands.PanAt);
        controller.BindMouseWheel(OxyPlot.PlotCommands.ZoomWheel);
        controller.BindMouseDown(OxyMouseButton.Right, OxyPlot.PlotCommands.ZoomRectangle);

        PlotView.Controller = controller;

        PlotView.PreviewMouseDown += OnPlotMouseDown;
        PlotView.PreviewMouseWheel += OnPlotMouseWheel;
        PlotView.MouseMove += OnPlotMouseMove;
        PlotView.MouseLeave += OnPlotMouseLeave;
    }

    private void OnPlotMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            var p = e.GetPosition(PlotView);
            if (_model.PlotArea.Width <= 0 || _model.PlotArea.Height <= 0 || !_model.PlotArea.Contains(p.X, p.Y))
            {
                HideCursorRuler();
            }
            else
            {
                ShowCursorRulerAt(p);
            }

            e.Handled = true;
            return;
        }

        if (_suppressAutoFitOff) return;
        if (AutoFitBtn.IsChecked == true)
            AutoFitBtn.IsChecked = false;
    }

    private void OnPlotMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_suppressAutoFitOff) return;
        if (AutoFitBtn.IsChecked == true)
            AutoFitBtn.IsChecked = false;
    }

    private void OnPlotMouseMove(object sender, MouseEventArgs e)
    {
        if (!_cursorRulerShown) return;
        if (_model.PlotArea.Width <= 0 || _model.PlotArea.Height <= 0) return;

        var p = e.GetPosition(PlotView);
        if (!_model.PlotArea.Contains(p.X, p.Y))
        {
            HideCursorRuler();
            return;
        }

        ShowCursorRulerAt(p);
    }

    private void OnPlotMouseLeave(object sender, MouseEventArgs e)
    {
        HideCursorRuler();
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
            MajorGridlineStyle = LineStyle.None,
            MinorGridlineStyle = LineStyle.None,
        };

        _leftAxis = new LinearAxis
        {
            Position = AxisPosition.Left,
            Key = "Left",
            MajorGridlineStyle = LineStyle.None,
            MinorGridlineStyle = LineStyle.None,
        };

        _rightAxis = new LinearAxis
        {
            Position = AxisPosition.Right,
            Key = "Right",
            MajorGridlineStyle = LineStyle.None,
            MinorGridlineStyle = LineStyle.None,
        };

        _model.Axes.Add(_timeAxis);
        _model.Axes.Add(_leftAxis);
        _model.Axes.Add(_rightAxis);

        _cursorLineX = new LineAnnotation
        {
            Type = LineAnnotationType.Vertical,
            Color = OxyColor.FromArgb(190, 48, 48, 48),
            LineStyle = LineStyle.None,
            StrokeThickness = 1.0,
            X = 0,
            Layer = AnnotationLayer.AboveSeries,
        };
        _cursorLineY = new LineAnnotation
        {
            Type = LineAnnotationType.Horizontal,
            Color = OxyColor.FromArgb(150, 48, 48, 48),
            LineStyle = LineStyle.None,
            StrokeThickness = 1.0,
            YAxisKey = "Left",
            Y = 0,
            Layer = AnnotationLayer.AboveSeries,
        };
        _cursorRulerShown = false;
        _model.Annotations.Add(_cursorLineX);
        _model.Annotations.Add(_cursorLineY);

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
                Decimator = Decimator.Decimate,
            };

            _model.Series.Add(series);
            _seriesMap[item.Channel] = series;
            _channelMap[item.Channel] = item;
        }
    }

    private int ResolveMaxPoints()
    {
        return Vm?.ChartMaxPoints ?? 5000;
    }

    private void EnsurePointBuffers(int size)
    {
        if (_snapBuf.Length < size)
            _snapBuf = new TrendPoint[size];

        if (_dpBuf.Length < size)
            _dpBuf = new DataPoint[size];
    }

    private static void DecimateToWidth(TrendPoint[] data, int count, int targetWidth, List<DataPoint> dest, out double min, out double max)
    {
        dest.Clear();
        if (count <= targetWidth)
        {
            min = double.MaxValue; max = double.MinValue;
            for (int i = 0; i < count; i++)
            {
                dest.Add(new DataPoint(DateTimeAxis.ToDouble(data[i].Time), data[i].Value));
                if (data[i].Value < min) min = data[i].Value;
                if (data[i].Value > max) max = data[i].Value;
            }
            return;
        }

        int step = count / targetWidth;
        min = double.MaxValue; max = double.MinValue;

        for (int col = 0; col < targetWidth; col++)
        {
            int start = col * step;
            int end = col < targetWidth - 1 ? start + step : count;
            if (start >= count) break;

            // 取桶内最后一个点（最接近当前时刻），同时记录桶内 min/max 用于统计
            var last = data[end - 1];
            dest.Add(new DataPoint(DateTimeAxis.ToDouble(last.Time), last.Value));

            for (int i = start; i < end; i++)
            {
                double v = data[i].Value;
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }
    }

    private static void ApplyEma(List<DataPoint> points, double alpha)
    {
        if (points.Count < 2) return;
        double ema = points[0].Y;
        for (int i = 1; i < points.Count; i++)
        {
            ema = alpha * points[i].Y + (1.0 - alpha) * ema;
            points[i] = new DataPoint(points[i].X, ema);
        }
    }

    private void RefreshChart()
    {
        if (_renderPending)
        {
            _renderScheduled = true;
            Vm?.ReportRenderResult(0, 0, 0, droppedFrame: true);
            return;
        }

        if (Vm?.Buffer is null) return;

        _renderPending = true;
        _renderScheduled = false;
        _anyDataChanged = false;
        var sw = Stopwatch.StartNew();

        try
        {
            bool needAxisReset = AutoFitBtn.IsChecked == true;
            bool updateStats = (DateTime.UtcNow - _lastStatUpdateUtc).TotalMilliseconds >= Vm.ChartStatIntervalMs;
            bool smooth = Vm.SmoothDisplay;
            int decimateTarget = Math.Max(MinDecimationWidth, (int)PlotView.ActualWidth);

            double leftMin = double.MaxValue;
            double leftMax = double.MinValue;
            double rightMin = double.MaxValue;
            double rightMax = double.MinValue;

            int visibleChannels = 0;
            int renderedPoints = 0;
            int maxPoints = ResolveMaxPoints();
            bool axisChanged = false;

            foreach (var (ch, series) in _seriesMap)
            {
                var item = _channelMap[ch];

                if (!item.IsVisible)
                {
                    series.IsVisible = false;
                    if (series.Points.Count > 0)
                    {
                        series.Points.Clear();
                        _lastRenderedTime.Remove(ch);
                        _anyDataChanged = true;
                    }
                    if (!string.IsNullOrEmpty(item.StatText))
                        item.StatText = string.Empty;
                    continue;
                }

                visibleChannels++;
                series.IsVisible = true;

                int bufferCount = Vm.Buffer.Count(ch);
                if (bufferCount == 0)
                {
                    if (series.Points.Count > 0)
                    {
                        series.Points.Clear();
                        _lastRenderedTime.Remove(ch);
                        _anyDataChanged = true;
                    }
                    if (updateStats && !string.IsNullOrEmpty(item.StatText))
                        item.StatText = string.Empty;
                    continue;
                }

                // 增量更新：只取上次渲染之后新增的点
                bool hasLastTime = _lastRenderedTime.TryGetValue(ch, out DateTime lastTime);
                EnsurePointBuffers(bufferCount);
                int newCount = hasLastTime
                    ? Vm.Buffer.GetNewerSnapshotInto(ch, lastTime, _snapBuf)
                    : 0;

                // 首次渲染、无新数据、或平滑模式 → 全量重建
                if (!hasLastTime || newCount == 0 || series.Points.Count == 0 || smooth)
                {
                    int displayCount = Math.Min(maxPoints, bufferCount);
                    int filled = Vm.Buffer.GetRecentSnapshotInto(ch, displayCount, _snapBuf);
                    if (filled == 0) continue;

                    // 无变化快速路径（仅非平滑模式，平滑模式需要重新降采样）
                    if (!smooth && series.Points.Count == filled && newCount == 0)
                    {
                        int last = filled - 1;
                        double newX = DateTimeAxis.ToDouble(_snapBuf[last].Time);
                        double newY = _snapBuf[last].Value;
                        var lastPt = series.Points[last];
                        if (Math.Abs(lastPt.X - newX) < 1e-10 && Math.Abs(lastPt.Y - newY) < 1e-10)
                        {
                            if ((updateStats || needAxisReset) && TryGetSeriesRange(series, out double cMin, out double cMax))
                            {
                                if (updateStats) UpdateStatText(item, ch, cMin, cMax);
                                IncludeAxisRange(item, cMin, cMax, ref leftMin, ref leftMax, ref rightMin, ref rightMax);
                            }
                            continue;
                        }
                    }

                    // 降采样 + EMA（平滑模式），或保留原始数据
                    _newPointsReuse.Clear();
                    if (smooth)
                    {
                        DecimateToWidth(_snapBuf, filled, decimateTarget, _newPointsReuse, out double sMin, out double sMax);
                        ApplyEma(_newPointsReuse, EmaAlpha);
                        renderedPoints += _newPointsReuse.Count;
                        series.Points.Clear();
                        series.Points.AddRange(_newPointsReuse);

                        if (filled > 0)
                            _lastRenderedTime[ch] = _snapBuf[filled - 1].Time;

                        if (updateStats) UpdateStatText(item, ch, sMin, sMax);
                        IncludeAxisRange(item, sMin, sMax, ref leftMin, ref leftMax, ref rightMin, ref rightMax);
                    }
                    else
                    {
                        double sMin = double.MaxValue, sMax = double.MinValue;
                        for (int i = 0; i < filled; i++)
                        {
                            var dp = new DataPoint(DateTimeAxis.ToDouble(_snapBuf[i].Time), _snapBuf[i].Value);
                            _newPointsReuse.Add(dp);
                            renderedPoints++;
                            double v = _snapBuf[i].Value;
                            if (v < sMin) sMin = v;
                            if (v > sMax) sMax = v;
                        }
                        series.Points.Clear();
                        series.Points.AddRange(_newPointsReuse);

                        if (filled > 0)
                            _lastRenderedTime[ch] = _snapBuf[filled - 1].Time;

                        if (updateStats) UpdateStatText(item, ch, sMin, sMax);
                        IncludeAxisRange(item, sMin, sMax, ref leftMin, ref leftMax, ref rightMin, ref rightMax);
                    }
                    _anyDataChanged = true;
                    continue;
                }

                // 增量更新：新数据追加到 series 尾部，切掉超出部分
                int totalAfter = series.Points.Count + newCount;
                int removeCount = totalAfter > maxPoints ? totalAfter - maxPoints : 0;

                if (removeCount >= series.Points.Count)
                {
                    series.Points.Clear();
                }
                else if (removeCount > 0)
                {
                    ((List<DataPoint>)series.Points).RemoveRange(0, removeCount);
                }

                double isMin = double.MaxValue, isMax = double.MinValue;
                _newPointsReuse.Clear();
                for (int i = 0; i < newCount; i++)
                {
                    var dp = new DataPoint(DateTimeAxis.ToDouble(_snapBuf[i].Time), _snapBuf[i].Value);
                    _newPointsReuse.Add(dp);
                    renderedPoints++;
                    double v = _snapBuf[i].Value;
                    if (v < isMin) isMin = v;
                    if (v > isMax) isMax = v;
                }
                series.Points.AddRange(_newPointsReuse);

                _lastRenderedTime[ch] = _snapBuf[newCount - 1].Time;

                if (updateStats)
                {
                    if (TryGetSeriesRange(series, out double fsMin, out double fsMax))
                        UpdateStatText(item, ch, fsMin, fsMax);
                }
                if (isMin <= isMax)
                    IncludeAxisRange(item, isMin, isMax, ref leftMin, ref leftMax, ref rightMin, ref rightMax);

                _anyDataChanged = true;
            }

            if (updateStats)
                _lastStatUpdateUtc = DateTime.UtcNow;

            if (needAxisReset && (DateTime.UtcNow - _lastAxisFitUtc).TotalMilliseconds >= Vm.ChartAutoFitIntervalMs)
            {
                _suppressAutoFitOff = true;
                if (leftMin <= leftMax) axisChanged |= SmoothApplyAxisRange(_leftAxis, leftMin, leftMax, ref _leftDisplayRange);
                if (rightMin <= rightMax) axisChanged |= SmoothApplyAxisRange(_rightAxis, rightMin, rightMax, ref _rightDisplayRange);
                if (_seriesMap.Values.FirstOrDefault(s => s.IsVisible && s.Points.Count > 1) is { } anySeries)
                {
                    _timeAxis.Zoom(anySeries.Points[0].X, anySeries.Points[^1].X);
                    axisChanged = true;
                }
                _lastAxisFitUtc = DateTime.UtcNow;
                _suppressAutoFitOff = false;
            }

            if (_cursorRulerShown)
            {
                var cursorText = BuildCursorRulerText(_cursorLineX.X, _cursorLineY.Y);
                Vm.CursorRulerText = cursorText;
                UpdateCursorPopup(cursorText);
            }

            if (_anyDataChanged || axisChanged)
                _model.InvalidatePlot(false);

            sw.Stop();
            Vm.ReportRenderResult(sw.Elapsed.TotalMilliseconds, visibleChannels, renderedPoints);

            // 如果在渲染过程中有新的刷新请求被 dropped，立即再调度一次
            if (_renderScheduled)
                _ = Dispatcher.InvokeAsync(RefreshChart);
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

    private static bool TryGetSeriesRange(LineSeries series, out double min, out double max)
    {
        min = double.MaxValue;
        max = double.MinValue;

        foreach (var point in series.Points)
        {
            if (point.Y < min) min = point.Y;
            if (point.Y > max) max = point.Y;
        }

        return min <= max;
    }

    private static void UpdateStatText(TrendChannelItem item, TrendChannel channel, double min, double max)
    {
        int chNum = Array.IndexOf(Enum.GetValues<TrendChannel>(), channel) + 1;
        string axis = item.RightAxis ? "右" : "左";
        item.StatText = $"CH{chNum}({axis}) max {max:F2}  min {min:F2}";
    }

    private static void IncludeAxisRange(
        TrendChannelItem item,
        double min,
        double max,
        ref double leftMin,
        ref double leftMax,
        ref double rightMin,
        ref double rightMax)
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

    private void Channel_Changed(object sender, RoutedEventArgs e) => RefreshChart();

    private void HideCursorRuler()
    {
        if (_cursorRulerShown)
        {
            _cursorLineX.LineStyle = LineStyle.None;
            _cursorLineY.LineStyle = LineStyle.None;
            _cursorRulerShown = false;
            _model.InvalidatePlot(false);
        }

        CursorInfoPopup.IsOpen = false;
        CursorInfoTextBlock.Text = string.Empty;

        if (Vm is not null && !string.IsNullOrEmpty(Vm.CursorRulerText))
            Vm.CursorRulerText = string.Empty;
    }

    private void ShowCursorRulerAt(Point mousePoint)
    {
        double x = _timeAxis.InverseTransform(mousePoint.X);
        if (!double.IsFinite(x)) return;

        double yLeft = _leftAxis.InverseTransform(mousePoint.Y);
        if (!double.IsFinite(yLeft)) return;

        _cursorLineX.X = x;
        _cursorLineY.Y = yLeft;
        _cursorLineX.LineStyle = LineStyle.Dash;
        _cursorLineY.LineStyle = LineStyle.Dash;
        _cursorRulerShown = true;

        var text = BuildCursorRulerText(x, yLeft);
        if (Vm is not null)
            Vm.CursorRulerText = text;

        UpdateCursorPopup(text, mousePoint);
        _model.InvalidatePlot(false);
    }

    private void UpdateCursorPopup(string text, Point? mousePoint = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            CursorInfoPopup.IsOpen = false;
            return;
        }

        CursorInfoTextBlock.Text = text.Replace(" | ", Environment.NewLine, StringComparison.Ordinal);

        if (mousePoint.HasValue)
        {
            const double popupOffset = 14.0;
            const double popupWidthEstimate = 280.0;
            const double popupHeightEstimate = 180.0;

            double x = mousePoint.Value.X + popupOffset;
            double y = mousePoint.Value.Y + popupOffset;
            if (x + popupWidthEstimate > PlotView.ActualWidth)
                x = Math.Max(0, mousePoint.Value.X - popupWidthEstimate - 8);
            if (y + popupHeightEstimate > PlotView.ActualHeight)
                y = Math.Max(0, mousePoint.Value.Y - popupHeightEstimate - 8);

            CursorInfoPopup.HorizontalOffset = x;
            CursorInfoPopup.VerticalOffset = y;
        }

        CursorInfoPopup.IsOpen = true;
    }

    private string BuildCursorRulerText(double x, double yLeft)
    {
        if (Vm is null) return string.Empty;

        var sb = new StringBuilder(320);
        DateTime t = _timeAxis.ConvertToDateTime(x).ToLocalTime();
        double yScreen = _leftAxis.Transform(yLeft);
        double yRight = _rightAxis.InverseTransform(yScreen);

        sb.Append($"游标 {t:HH:mm:ss.fff} | YL {yLeft:F2}");
        if (double.IsFinite(yRight))
            sb.Append($" | YR {yRight:F2}");

        foreach (var (ch, series) in _seriesMap)
        {
            if (!series.IsVisible || series.Points.Count == 0) continue;
            if (!TryGetInterpolatedY(series.Points, x, out double y)) continue;

            var item = _channelMap[ch];
            sb.Append($" | {item.DisplayName} {y:F2} {item.Unit}");
        }

        return sb.ToString();
    }

    private static bool TryGetInterpolatedY(IList<DataPoint> points, double x, out double y)
    {
        y = 0;
        int count = points.Count;
        if (count <= 0) return false;

        if (x <= points[0].X)
        {
            y = points[0].Y;
            return true;
        }

        if (x >= points[count - 1].X)
        {
            y = points[count - 1].Y;
            return true;
        }

        int lo = 0;
        int hi = count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (points[mid].X <= x) lo = mid;
            else hi = mid;
        }

        var p0 = points[lo];
        var p1 = points[hi];
        double dx = p1.X - p0.X;
        if (Math.Abs(dx) < 1e-12)
        {
            y = p0.Y;
            return true;
        }

        double alpha = (x - p0.X) / dx;
        y = p0.Y + ((p1.Y - p0.Y) * alpha);
        return true;
    }
}
