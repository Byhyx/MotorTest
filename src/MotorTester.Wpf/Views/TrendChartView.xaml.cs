using System.Collections.Generic;
using System.ComponentModel;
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
using System.Windows.Data;
using System.Windows.Input;

namespace MotorTester.Wpf.Views;

public partial class TrendChartView : UserControl
{
    private readonly ILogger<TrendChartView>? _logger;
    private PlotModel _model = new();
    private LinearAxis _leftAxis = new();
    private LinearAxis _rightAxis = new();
    private Axis _timeAxis = new LinearAxis();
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
    private CollectionViewSource? _quickParamViewSource;
    private bool _quickEnterCommitting;
    private bool _quickCancellingEdit;
    private DateTime _lastAxisFitUtc = DateTime.MinValue;
    private DateTime _lastStatUpdateUtc = DateTime.MinValue;
    private (double Min, double Max)? _leftDisplayRange;
    private (double Min, double Max)? _rightDisplayRange;

    // ── 记录对比叠加状态 ─────────────────────────────────────
    private bool _comparisonMode;                 // 当前是否处于相对秒对比模式
    private bool _forceComparisonXFit;            // 进入/切换对比时强制按记录时长并集拟合一次 X 轴
    private bool _needsInitialFit;                // 重建坐标轴后至少拟合一次（自适应关闭时也先显示数据）
    private DateTime? _liveOrigin;                // 活动记录的起点（用于 live 相对秒）
    private DateTime? _liveSeedTime;              // 开始记录前缓冲中最新的采样时间
    private readonly TrendPoint[] _singlePointBuf = new TrendPoint[1];
    private readonly List<LineSeries> _recordSeries = new();
    private readonly Dictionary<TrendChannel, (double Min, double Max)> _recordChannelRanges = new();

    private const int RecordDecimationTarget = 3000;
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
            _boundVm.RecordsChanged -= OnRecordsChanged;
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm.SetUiActive(false);
        }

        _boundVm = Vm;
        if (_boundVm is null) return;

        _boundVm.ChartRefreshRequested -= RefreshChart;
        _boundVm.ChartRefreshRequested += RefreshChart;
        _boundVm.RecordsChanged -= OnRecordsChanged;
        _boundVm.RecordsChanged += OnRecordsChanged;
        _boundVm.PropertyChanged -= OnVmPropertyChanged;
        _boundVm.PropertyChanged += OnVmPropertyChanged;
        _boundVm.SetUiActive(IsVisible);

        // 节点切换后重新初始化对比/live 状态
        ResetLiveTracking();
        _comparisonMode = _boundVm.HasComparisonSelection;
        _forceComparisonXFit = _comparisonMode;
        _lastAxisFitUtc = DateTime.MinValue;
        _leftDisplayRange = null;
        _rightDisplayRange = null;
        _lastRenderedTime.Clear();
        _cursorRulerShown = false;
        CursorInfoPopup.IsOpen = false;

        BuildModel();
        BindQuickParameters();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TrendChartViewModel.IsRecording) || _boundVm is null)
            return;

        if (_boundVm.IsRecording)
        {
            // 记录起点 = 本次记录的第一条采样（在刷新时从缓冲中定位）
            _liveOrigin = null;
            _liveSeedTime = GetLatestBufferTime();
        }
        else
        {
            _liveOrigin = null;
            _liveSeedTime = null;
        }
    }

    private void ResetLiveTracking()
    {
        _liveOrigin = null;
        _liveSeedTime = _boundVm?.IsRecording == true ? GetLatestBufferTime() : null;
    }

    private DateTime? GetLatestBufferTime()
    {
        var buffer = _boundVm?.Buffer;
        if (buffer is null) return null;
        int filled = buffer.GetRecentSnapshotInto(TrendChannel.Speed, 1, _singlePointBuf);
        return filled > 0 ? _singlePointBuf[0].Time : null;
    }

    /// <summary>
    /// 记录增删或对比勾选变化：切换/重建叠加曲线。
    /// 静态系列只在此处、通道勾选变化与进出对比模式时重建。
    /// </summary>
    private void OnRecordsChanged()
    {
        if (Vm is null) return;

        bool compare = Vm.HasComparisonSelection;
        if (compare != _comparisonMode)
        {
            _comparisonMode = compare;
            _forceComparisonXFit = compare;
            _lastAxisFitUtc = DateTime.MinValue;
            _leftDisplayRange = null;
            _rightDisplayRange = null;
            _lastRenderedTime.Clear();
            _cursorRulerShown = false;
            CursorInfoPopup.IsOpen = false;
            BuildModel();
        }
        else if (compare)
        {
            // 勾选集合变化：按新的记录时长并集重新拟合 X 轴
            _forceComparisonXFit = true;
            _lastAxisFitUtc = DateTime.MinValue;
            RebuildRecordSeries();
        }

        RefreshChart();
    }

    private void BuildModel()
    {
        _model = new PlotModel { Background = OxyColors.White };
        _recordSeries.Clear();
        _recordChannelRanges.Clear();
        _needsInitialFit = true;

        // 对比模式：X 轴为相对秒（记录起点对齐）；普通模式：日期时间轴增量渲染
        if (_comparisonMode)
        {
            _timeAxis = new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "时间 (s)",
                MajorGridlineStyle = LineStyle.None,
                MinorGridlineStyle = LineStyle.None,
            };
        }
        else
        {
            _timeAxis = new DateTimeAxis
            {
                Position = AxisPosition.Bottom,
                StringFormat = "HH:mm:ss",
                MajorGridlineStyle = LineStyle.None,
                MinorGridlineStyle = LineStyle.None,
            };
        }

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
        if (_comparisonMode)
            RebuildRecordSeries();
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
                TrackerFormatString = _comparisonMode
                    ? "{0}\n{2:0.###} s\n{4:F2}"
                    : "{0}\n{2:HH:mm:ss.fff}\n{4:F2}",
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

        // 勾选状态变化兜底：必要时切换模式并重建轴（正常路径由 RecordsChanged 触发）
        bool compare = Vm.HasComparisonSelection;
        if (compare != _comparisonMode)
        {
            _comparisonMode = compare;
            _forceComparisonXFit = compare;
            _lastAxisFitUtc = DateTime.MinValue;
            _leftDisplayRange = null;
            _rightDisplayRange = null;
            _lastRenderedTime.Clear();
            _cursorRulerShown = false;
            CursorInfoPopup.IsOpen = false;
            BuildModel();
        }

        _renderPending = true;
        _renderScheduled = false;
        _anyDataChanged = false;
        var sw = Stopwatch.StartNew();

        try
        {
            if (_comparisonMode)
            {
                RefreshComparisonChartCore(sw);
            }
            else
            {
                if (Vm.IsRecording) EnsureLiveOrigin();
                RefreshDateTimeChartCore(sw);
            }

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

    /// <summary>普通模式：DateTimeAxis + 增量渲染（原有逻辑）</summary>
    private void RefreshDateTimeChartCore(Stopwatch sw)
    {
            var vm = Vm;
            if (vm is null || vm.Buffer is null) return;

            bool needAxisReset = AutoFitBtn.IsChecked == true;
            bool updateStats = (DateTime.UtcNow - _lastStatUpdateUtc).TotalMilliseconds >= vm.ChartStatIntervalMs;
            bool smooth = vm.SmoothDisplay;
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

                int bufferCount = vm.Buffer.Count(ch);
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
                    ? vm.Buffer.GetNewerSnapshotInto(ch, lastTime, _snapBuf)
                    : 0;

                // 首次渲染、无新数据、或平滑模式 → 全量重建
                if (!hasLastTime || newCount == 0 || series.Points.Count == 0 || smooth)
                {
                    int displayCount = Math.Min(maxPoints, bufferCount);
                    int filled = vm.Buffer.GetRecentSnapshotInto(ch, displayCount, _snapBuf);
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

            if ((needAxisReset || _needsInitialFit) && (DateTime.UtcNow - _lastAxisFitUtc).TotalMilliseconds >= vm.ChartAutoFitIntervalMs)
            {
                _needsInitialFit = false;
                _suppressAutoFitOff = true;
                if (leftMin <= leftMax) axisChanged |= SmoothApplyAxisRange(_leftAxis, leftMin, leftMax, ref _leftDisplayRange);
                if (rightMin <= rightMax) axisChanged |= SmoothApplyAxisRange(_rightAxis, rightMin, rightMax, ref _rightDisplayRange);

                int windowSeconds = vm.DisplayWindowSeconds;
                if (windowSeconds > 0)
                {
                    // 跟随最近 N 秒：让一次加/匀速/减速过程铺满整个图
                    double latestX = double.MinValue;
                    foreach (var s in _seriesMap.Values)
                    {
                        if (!s.IsVisible || s.Points.Count == 0) continue;
                        double x = s.Points[^1].X;
                        if (x > latestX) latestX = x;
                    }

                    if (latestX > double.MinValue)
                    {
                        _timeAxis.Zoom(latestX - windowSeconds / 86400.0, latestX);
                        axisChanged = true;
                    }
                }
                else if (_seriesMap.Values.FirstOrDefault(s => s.IsVisible && s.Points.Count > 1) is { } anySeries)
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
                vm.CursorRulerText = cursorText;
                UpdateCursorPopup(cursorText);
            }

            if (_anyDataChanged || axisChanged)
                _model.InvalidatePlot(false);

            sw.Stop();
            vm.ReportRenderResult(sw.Elapsed.TotalMilliseconds, visibleChannels, renderedPoints);
    }

    /// <summary>
    /// 对比模式刷新：静态记录系列不重建，仅更新 live 段、统计与坐标轴。
    /// X 轴为相对秒，忽略 DisplayWindowSeconds 跟随，目标范围 = 选中记录时长并集 +5%。
    /// </summary>
    private void RefreshComparisonChartCore(Stopwatch sw)
    {
        var vm = Vm;
        var buffer = vm?.Buffer;
        if (vm is null || buffer is null) return;

        bool needAxisReset = AutoFitBtn.IsChecked == true;
        bool updateStats = (DateTime.UtcNow - _lastStatUpdateUtc).TotalMilliseconds >= vm.ChartStatIntervalMs;
        int decimateTarget = Math.Max(MinDecimationWidth, (int)PlotView.ActualWidth);
        int maxPoints = ResolveMaxPoints();
        EnsurePointBuffers(maxPoints);

        bool live = vm.IsRecording;
        if (live) EnsureLiveOrigin();
        live = live && _liveOrigin.HasValue;

        double leftMin = double.MaxValue;
        double leftMax = double.MinValue;
        double rightMin = double.MaxValue;
        double rightMax = double.MinValue;

        int visibleChannels = 0;
        int renderedPoints = 0;
        bool dataChanged = false;
        double liveMaxX = 0;

        foreach (var (ch, series) in _seriesMap)
        {
            var item = _channelMap[ch];

            if (!item.IsVisible)
            {
                series.IsVisible = false;
                if (series.Points.Count > 0)
                {
                    series.Points.Clear();
                    dataChanged = true;
                }
                if (!string.IsNullOrEmpty(item.StatText))
                    item.StatText = string.Empty;
                continue;
            }

            visibleChannels++;
            bool hasRange = false;
            double chMin = double.MaxValue;
            double chMax = double.MinValue;

            // 静态记录系列的范围（构建时缓存）
            if (_recordChannelRanges.TryGetValue(ch, out var recordRange))
            {
                chMin = recordRange.Min;
                chMax = recordRange.Max;
                hasRange = true;
            }

            if (live)
            {
                // live：只显示本次记录开始之后的采样，X = 相对记录起点秒
                int filled = buffer.GetRecentSnapshotInto(ch, maxPoints, _snapBuf);
                DateTime origin = _liveOrigin!.Value;
                int segStart = -1;
                for (int i = 0; i < filled; i++)
                {
                    if (_snapBuf[i].Time >= origin)
                    {
                        segStart = i;
                        break;
                    }
                }

                if (segStart >= 0)
                {
                    int segCount = filled - segStart;
                    _newPointsReuse.Clear();
                    DecimateLiveSegment(_snapBuf, segStart, segCount, origin, decimateTarget,
                        _newPointsReuse, out double lMin, out double lMax);
                    if (vm.SmoothDisplay)
                        ApplyEma(_newPointsReuse, EmaAlpha);

                    if (_newPointsReuse.Count > 0)
                    {
                        series.IsVisible = true;
                        series.Points.Clear();
                        series.Points.AddRange(_newPointsReuse);
                        renderedPoints += _newPointsReuse.Count;
                        dataChanged = true;

                        double lastX = _newPointsReuse[^1].X;
                        if (lastX > liveMaxX) liveMaxX = lastX;

                        if (lMin < chMin) chMin = lMin;
                        if (lMax > chMax) chMax = lMax;
                        hasRange = true;
                    }
                    else
                    {
                        series.IsVisible = false;
                        if (series.Points.Count > 0)
                        {
                            series.Points.Clear();
                            dataChanged = true;
                        }
                    }
                }
                else
                {
                    series.IsVisible = false;
                    if (series.Points.Count > 0)
                    {
                        series.Points.Clear();
                        dataChanged = true;
                    }
                }
            }
            else
            {
                // 未记录时不渲染冻结的 live 缓存
                series.IsVisible = false;
                if (series.Points.Count > 0)
                {
                    series.Points.Clear();
                    dataChanged = true;
                }
            }

            if (hasRange)
            {
                if (updateStats)
                    UpdateStatText(item, ch, chMin, chMax);
                IncludeAxisRange(item, chMin, chMax, ref leftMin, ref leftMax, ref rightMin, ref rightMax);
            }
            else if (!string.IsNullOrEmpty(item.StatText))
            {
                item.StatText = string.Empty;
            }
        }

        if (updateStats)
            _lastStatUpdateUtc = DateTime.UtcNow;

        bool axisChanged = false;

        // X 轴：进入/切换对比或自适应开启时，拟合选中记录时长并集 +5%
        bool needXFit = _forceComparisonXFit
            || (needAxisReset && (DateTime.UtcNow - _lastAxisFitUtc).TotalMilliseconds >= vm.ChartAutoFitIntervalMs);

        if (needXFit && TryGetComparisonXMax(live, liveMaxX, out double xMax))
        {
            double pad = Math.Max(0.15, xMax * 0.05);
            _suppressAutoFitOff = true;
            _timeAxis.Zoom(0, xMax + pad);
            _suppressAutoFitOff = false;
            _forceComparisonXFit = false;
            axisChanged = true;
        }

        if ((needAxisReset || _needsInitialFit) && (DateTime.UtcNow - _lastAxisFitUtc).TotalMilliseconds >= vm.ChartAutoFitIntervalMs)
        {
            _needsInitialFit = false;
            _suppressAutoFitOff = true;
            if (leftMin <= leftMax) axisChanged |= SmoothApplyAxisRange(_leftAxis, leftMin, leftMax, ref _leftDisplayRange);
            if (rightMin <= rightMax) axisChanged |= SmoothApplyAxisRange(_rightAxis, rightMin, rightMax, ref _rightDisplayRange);
            _suppressAutoFitOff = false;
            _lastAxisFitUtc = DateTime.UtcNow;
        }

        if (_cursorRulerShown)
        {
            var cursorText = BuildCursorRulerText(_cursorLineX.X, _cursorLineY.Y);
            vm.CursorRulerText = cursorText;
            UpdateCursorPopup(cursorText);
        }

        if (dataChanged || axisChanged)
            _model.InvalidatePlot(false);

        sw.Stop();
        vm.ReportRenderResult(sw.Elapsed.TotalMilliseconds, visibleChannels, renderedPoints);
    }

    /// <summary>对比模式 X 轴目标范围：选中记录时长并集与 live 当前时长的较大者</summary>
    private bool TryGetComparisonXMax(bool live, double liveMaxX, out double xMax)
    {
        xMax = 0;
        if (Vm is null) return false;

        foreach (var record in Vm.Records)
        {
            if (!record.IsSelected) continue;
            double duration = record.Record.Duration.TotalSeconds;
            if (duration > xMax) xMax = duration;
        }

        if (live && liveMaxX > xMax) xMax = liveMaxX;
        return xMax > 0;
    }

    /// <summary>定位活动记录的起点：优先取活动捕获的首条采样时间（与 record.StartTime 同源）</summary>
    private void EnsureLiveOrigin()
    {
        if (_liveOrigin.HasValue || Vm?.Buffer is null || !Vm.IsRecording) return;

        // 活动捕获已有采样：直接使用其首采样时间，保证与记录叠加的 X 轴严格对齐
        if (Vm.ActiveRecordStartTime is { } captureStart)
        {
            _liveOrigin = captureStart;
            return;
        }

        int maxPoints = ResolveMaxPoints();
        EnsurePointBuffers(maxPoints);
        int filled = Vm.Buffer.GetRecentSnapshotInto(TrendChannel.Speed, maxPoints, _snapBuf);
        if (filled == 0) return;

        if (_liveSeedTime.HasValue)
        {
            DateTime seed = _liveSeedTime.Value;
            for (int i = 0; i < filled; i++)
            {
                if (_snapBuf[i].Time > seed)
                {
                    _liveOrigin = _snapBuf[i].Time;
                    return;
                }
            }
            return; // 新采样尚未到达，下一帧再试
        }

        // 记录开始时缓冲为空（或中途附挂）：以当前最旧可见采样作为起点
        _liveOrigin = _snapBuf[0].Time;
    }

    /// <summary>live 段抽稀：X 相对记录起点秒，桶内取最后一点，min/max 扫描全段用于统计</summary>
    private static void DecimateLiveSegment(
        TrendPoint[] data, int startIdx, int count, DateTime origin, int targetWidth,
        List<DataPoint> dest, out double min, out double max)
    {
        dest.Clear();
        min = double.MaxValue;
        max = double.MinValue;
        if (count <= 0) return;

        double ToX(TrendPoint p) => (p.Time - origin).TotalSeconds;

        if (count <= targetWidth)
        {
            for (int i = 0; i < count; i++)
            {
                var p = data[startIdx + i];
                dest.Add(new DataPoint(ToX(p), p.Value));
                if (p.Value < min) min = p.Value;
                if (p.Value > max) max = p.Value;
            }
            return;
        }

        int step = count / targetWidth;
        for (int col = 0; col < targetWidth; col++)
        {
            int start = col * step;
            int end = col < targetWidth - 1 ? start + step : count;
            if (start >= count) break;

            var last = data[startIdx + end - 1];
            dest.Add(new DataPoint(ToX(last), last.Value));

            for (int i = start; i < end; i++)
            {
                double v = data[startIdx + i].Value;
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }
    }

    /// <summary>静态记录抽稀：约 targetWidth 点/系列，X 相对记录起点秒</summary>
    private static List<DataPoint> DecimateRecordPoints(
        IReadOnlyList<TrendPoint> data, DateTime origin, int targetWidth,
        out double min, out double max)
    {
        var dest = new List<DataPoint>(Math.Min(data.Count, targetWidth));
        min = double.MaxValue;
        max = double.MinValue;

        int count = data.Count;
        if (count == 0) return dest;

        double ToX(TrendPoint p) => (p.Time - origin).TotalSeconds;

        if (count <= targetWidth)
        {
            for (int i = 0; i < count; i++)
            {
                var p = data[i];
                dest.Add(new DataPoint(ToX(p), p.Value));
                if (p.Value < min) min = p.Value;
                if (p.Value > max) max = p.Value;
            }
            return dest;
        }

        int step = count / targetWidth;
        for (int col = 0; col < targetWidth; col++)
        {
            int start = col * step;
            int end = col < targetWidth - 1 ? start + step : count;
            if (start >= count) break;

            var last = data[end - 1];
            dest.Add(new DataPoint(ToX(last), last.Value));

            for (int i = start; i < end; i++)
            {
                double v = data[i].Value;
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }

        return dest;
    }

    /// <summary>
    /// 重建静态记录叠加系列：仅在 RecordsChanged / 通道勾选变化 / 进出对比模式时调用。
    /// 每条选中记录 × 每个可见通道一条 series，颜色沿用通道 Palette，线型按记录 LineStyleIndex。
    /// </summary>
    private void RebuildRecordSeries()
    {
        foreach (var series in _recordSeries)
            _model.Series.Remove(series);
        _recordSeries.Clear();
        _recordChannelRanges.Clear();

        if (!_comparisonMode || Vm is null) return;

        var selected = Vm.Records.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0) return;

        foreach (var recordItem in selected)
        {
            var lineStyle = recordItem.LineStyleIndex switch
            {
                0 => LineStyle.Solid,
                1 => LineStyle.Dash,
                2 => LineStyle.DashDot,
                _ => LineStyle.Dot,
            };

            foreach (var item in Vm.Channels)
            {
                if (!item.IsVisible) continue;

                var points = recordItem.Record.GetChannel(item.Channel);
                if (points.Count == 0) continue;

                var data = DecimateRecordPoints(
                    points, recordItem.Record.StartTime, RecordDecimationTarget,
                    out double min, out double max);
                if (data.Count == 0) continue;

                var series = new LineSeries
                {
                    Title = $"{recordItem.Name} {item.DisplayName}",
                    Color = Palette[(int)item.Channel % Palette.Length],
                    StrokeThickness = 1.5,
                    LineStyle = lineStyle,
                    YAxisKey = item.RightAxis ? "Right" : "Left",
                    TrackerFormatString = "{0}\n{2:0.###} s\n{4:F2}",
                };
                series.Points.AddRange(data);

                _model.Series.Add(series);
                _recordSeries.Add(series);

                if (_recordChannelRanges.TryGetValue(item.Channel, out var range))
                    _recordChannelRanges[item.Channel] =
                        (Math.Min(range.Min, min), Math.Max(range.Max, max));
                else
                    _recordChannelRanges[item.Channel] = (min, max);
            }
        }

        _model.InvalidatePlot(false);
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

    private void Channel_Changed(object sender, RoutedEventArgs e)
    {
        // 通道勾选变化：立即按新通道集合重拟坐标轴（不受拟合节流限制），对比模式还要重建记录叠加系列
        _lastAxisFitUtc = DateTime.MinValue;
        _leftDisplayRange = null;
        _rightDisplayRange = null;
        _needsInitialFit = true;
        if (_comparisonMode)
            RebuildRecordSeries();
        RefreshChart();
    }

    private void DisplayWindow_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Vm is null) return;

        // 选择了固定窗口时自动开启"自适应"，让时间轴持续跟随最新数据
        if (Vm.DisplayWindowSeconds > 0 && AutoFitBtn.IsChecked != true)
            AutoFitBtn.IsChecked = true;
        else
            RefreshChart();
    }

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
        double yScreen = _leftAxis.Transform(yLeft);
        double yRight = _rightAxis.InverseTransform(yScreen);

        // 对比模式：X 为相对秒，遍历全部可见线条（live + 记录叠加），标题用 series.Title
        if (_comparisonMode)
        {
            sb.Append($"游标 t={x:F2}s | YL {yLeft:F2}");
            if (double.IsFinite(yRight))
                sb.Append($" | YR {yRight:F2}");

            foreach (var series in _model.Series.OfType<LineSeries>())
            {
                if (!series.IsVisible || series.Points.Count == 0) continue;
                if (!TryGetInterpolatedY(series.Points, x, out double y)) continue;
                sb.Append($" | {series.Title} {y:F2}");
            }

            return sb.ToString();
        }

        DateTime t = ((DateTimeAxis)_timeAxis).ConvertToDateTime(x).ToLocalTime();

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

    // ── 右侧实时调参面板 ─────────────────────────────────────

    private void TuningPanelBtn_Changed(object sender, RoutedEventArgs e)
    {
        if (TuningPanel is null || TuningSplitter is null || SplitterCol is null || TuningPanelCol is null)
            return;

        bool show = TuningPanelBtn.IsChecked == true;
        TuningPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        TuningSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SplitterCol.Width = show ? new GridLength(8) : new GridLength(0);
        TuningPanelCol.MinWidth = show ? 280 : 0;
        TuningPanelCol.Width = show ? new GridLength(360) : new GridLength(0);
    }

    private void BindQuickParameters()
    {
        if (QuickParamGrid is null) return;

        var paramVm = _boundVm?.Parameter;
        if (paramVm is null)
        {
            _quickParamViewSource = null;
            QuickParamGrid.ItemsSource = null;
            UpdateSelectedParamPanel(null);
            return;
        }

        _quickParamViewSource = new CollectionViewSource { Source = paramVm.Items };
        _quickParamViewSource.Filter += OnQuickParamFilter;
        QuickParamGrid.ItemsSource = _quickParamViewSource.View;
        UpdateSelectedParamPanel(QuickParamGrid.SelectedItem as ParameterItem);
    }

    private void OnQuickParamFilter(object sender, FilterEventArgs e)
    {
        if (e.Item is not ParameterItem item)
        {
            e.Accepted = false;
            return;
        }

        if (WritableOnlyCheckBox?.IsChecked == true && !item.CanWrite)
        {
            e.Accepted = false;
            return;
        }

        var keyword = QuickParamSearchBox?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(keyword))
        {
            e.Accepted = true;
            return;
        }

        e.Accepted = item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                  || item.Address.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    private void QuickParamSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        => _quickParamViewSource?.View?.Refresh();

    private void QuickParamFilter_Changed(object sender, RoutedEventArgs e)
        => _quickParamViewSource?.View?.Refresh();

    private void QuickParamGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => UpdateSelectedParamPanel(QuickParamGrid.SelectedItem as ParameterItem);

    private void UpdateSelectedParamPanel(ParameterItem? item)
    {
        if (SelectedParamLabel is null || QuickValueBox is null || QuickReadBtn is null || QuickWriteBtn is null)
            return;

        if (item is null)
        {
            SelectedParamLabel.Text = "请选择参数";
            QuickValueBox.Text = string.Empty;
            QuickValueBox.IsEnabled = false;
            QuickReadBtn.IsEnabled = false;
            QuickWriteBtn.IsEnabled = false;
            return;
        }

        var meta = string.IsNullOrWhiteSpace(item.Unit) ? item.EffectText : $"{item.Unit} | {item.EffectText}";
        SelectedParamLabel.Text = $"{item.Address} {item.Name} ({meta})";
        QuickValueBox.Text = item.CanRead && item.CurrentValue != "-" && item.CurrentValue != "读取失败"
            ? item.CurrentValue
            : string.Empty;
        QuickValueBox.IsEnabled = item.CanWrite;
        QuickReadBtn.IsEnabled = item.CanRead;
        QuickWriteBtn.IsEnabled = item.CanWrite;
    }

    private async void QuickReadParam_Click(object sender, RoutedEventArgs e)
    {
        if (QuickParamGrid.SelectedItem is not ParameterItem item || Vm?.Parameter is null)
            return;

        await Vm.Parameter.ReadItemAsync(item);
        if (ReferenceEquals(QuickParamGrid.SelectedItem, item) && item.ReadStatus == ReadStatus.Ok)
            QuickValueBox.Text = item.CurrentValue;
    }

    private async void QuickWriteParam_Click(object sender, RoutedEventArgs e)
    {
        await CommitQuickValueWriteAsync();
    }

    private async void QuickValueBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await CommitQuickValueWriteAsync();
    }

    /// <summary>快捷参数行：Enter 提交写入；只读参数忽略</summary>
    private async void QuickParamRow_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender is not TextBox tb || tb.Tag is not ParameterItem item) return;

        e.Handled = true;
        if (!item.CanWrite || Vm?.Parameter is null) return;

        var text = tb.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        await Vm.Parameter.WriteItemAsync(item, text);
        // 回填 item.CurrentValue（强制刷新绑定目标，失败时恢复为真实值便于修正）
        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }

    private async Task CommitQuickValueWriteAsync()
    {
        if (QuickParamGrid.SelectedItem is not ParameterItem item || Vm?.Parameter is null)
            return;
        if (!item.CanWrite) return;

        var text = QuickValueBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        await Vm.Parameter.WriteItemAsync(item, text);
        if (ReferenceEquals(QuickParamGrid.SelectedItem, item) && item.CurrentValue != "-" && item.CurrentValue != "读取失败")
            QuickValueBox.Text = item.CurrentValue;
    }

    private void QuickEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.Tag is not ParameterItem item) return;

        if (e.Key == Key.Enter)
        {
            var text = tb.Text;
            _quickEnterCommitting = true;
            QuickParamGrid.CommitEdit(DataGridEditingUnit.Row, exitEditingMode: true);
            _ = WriteGridItemAndSyncAsync(item, text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.RollbackWrite();
            QuickParamGrid.CancelEdit();
            e.Handled = true;
        }
    }

    private async Task WriteGridItemAndSyncAsync(ParameterItem item, string text)
    {
        if (Vm?.Parameter is null) return;
        await Vm.Parameter.WriteItemAsync(item, text);
        if (ReferenceEquals(QuickParamGrid.SelectedItem, item) && item.CurrentValue != "-" && item.CurrentValue != "读取失败")
            QuickValueBox.Text = item.CurrentValue;
    }

    private void QuickParamGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;

        if (_quickEnterCommitting)
        {
            _quickEnterCommitting = false;
            return;
        }

        if (_quickCancellingEdit) return;

        if (e.Row.Item is ParameterItem item)
            item.RollbackWrite();

        _quickCancellingEdit = true;
        e.Cancel = true;
        _quickCancellingEdit = false;
    }
}
