using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace MotorTester.Wpf.ViewModels;

public partial class FrameTrendViewModel : ObservableObject, IDisposable
{
    private const string LeftAxisKey = "Left";
    private const string RightAxisKey = "Right";

    private readonly ICanBus _canBus;
    private readonly LineSeries[] _series = new LineSeries[4];
    private readonly ChannelConfig[] _configs = new ChannelConfig[4];
    private readonly DateTime[] _lastSampleTimes = new DateTime[4];
    private readonly object _statsLock = new();
    private CancellationTokenSource _flushCts = new();
    private Task _flushTask = Task.CompletedTask;
    private bool _flushRunning;
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly object _pendingPointsLock = new();
    private readonly Queue<PendingPoint> _pendingPoints = new();
    private readonly object _samplingLock = new();
    private readonly object _sessionSamplesLock = new();
    private readonly List<TrendSample> _sessionSamples = new();
    private const int ChartSamplesCapacity = 40000; // MaxPoints(max=10000) * 4
    private readonly object _chartSamplesLock = new();
    private TrendSampleRingBuffer _chartSamples = new(ChartSamplesCapacity);
    private readonly FrameReplayPlayer _replayPlayer;
    private bool _settingAxis;
    private int _sampleCount;
    private long _csvSampleCount;

    // 增量统计
    private readonly double[] _chSum = new double[4];
    private readonly double[] _chMin = new double[4];
    private readonly double[] _chMax = new double[4];
    private readonly int[] _chCount = new int[4];

    // 批量缓冲区，避免每次 new List
    private readonly List<PendingPoint> _flushBatch = new(256);
    private readonly List<DataPoint>[] _chPointLists = [new(256), new(256), new(256), new(256)];
    private DateTime _lastInvalidateUtc = DateTime.MinValue;

    [ObservableProperty] private bool _enable1 = true;
    [ObservableProperty] private string _cobId1 = "180";
    [ObservableProperty] private string _startByte1 = "0";
    [ObservableProperty] private string _endByte1 = "3";
    [ObservableProperty] private bool _useRightAxis1;
    [ObservableProperty] private bool _isSigned1 = true;
    [ObservableProperty] private string _scale1 = "1";
    [ObservableProperty] private string _offset1 = "0";
    [ObservableProperty] private string _alias1 = "";
    [ObservableProperty] private bool _enable2;
    [ObservableProperty] private string _cobId2 = "181";
    [ObservableProperty] private string _startByte2 = "0";
    [ObservableProperty] private string _endByte2 = "3";
    [ObservableProperty] private bool _useRightAxis2;
    [ObservableProperty] private bool _isSigned2 = true;
    [ObservableProperty] private string _scale2 = "1";
    [ObservableProperty] private string _offset2 = "0";
    [ObservableProperty] private string _alias2 = "";
    [ObservableProperty] private bool _enable3;
    [ObservableProperty] private string _cobId3 = "182";
    [ObservableProperty] private string _startByte3 = "0";
    [ObservableProperty] private string _endByte3 = "3";
    [ObservableProperty] private bool _useRightAxis3 = true;
    [ObservableProperty] private bool _isSigned3 = true;
    [ObservableProperty] private string _scale3 = "1";
    [ObservableProperty] private string _offset3 = "0";
    [ObservableProperty] private string _alias3 = "";
    [ObservableProperty] private bool _enable4;
    [ObservableProperty] private string _cobId4 = "183";
    [ObservableProperty] private string _startByte4 = "0";
    [ObservableProperty] private string _endByte4 = "3";
    [ObservableProperty] private bool _useRightAxis4 = true;
    [ObservableProperty] private bool _isSigned4 = true;
    [ObservableProperty] private string _scale4 = "1";
    [ObservableProperty] private string _offset4 = "0";
    [ObservableProperty] private string _alias4 = "";
    [ObservableProperty] private int _sampleIntervalMs = 100;
    [ObservableProperty] private int _maxPoints = 5000;
    [ObservableProperty] private bool _saveAllDecodedFramesToCsv = true;
    [ObservableProperty] private string _statusText = "未启动";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _autoScroll = true;

    partial void OnAutoScrollChanged(bool value)
    {
        if (value && PlotModel.Axes[0] is LinearAxis xAxis)
        {
            _settingAxis = true;
            xAxis.Zoom(Math.Max(0, _sampleCount - MaxPoints), _sampleCount);
            _settingAxis = false;
            PlotModel.InvalidatePlot(true);
        }
    }
    [ObservableProperty] private bool _robustAutoFit = true;
    [ObservableProperty] private bool _smoothDisplay = true;

    partial void OnSmoothDisplayChanged(bool value)
    {
        if (value)
        {
            // 开启平滑：对现有数据降采样 + EMA
            FlushPendingPoints();
            for (int ch = 0; ch < 4; ch++)
            {
                var backing = (List<DataPoint>)_series[ch].Points;
                if (backing.Count > DecimationTargetWidth)
                {
                    DecimateDataPoints(backing, DecimationTargetWidth);
                    ApplyEmaDataPoints(backing, 0.2);
                }
            }
        }
        PlotModel.InvalidatePlot(true);
    }

    // 通道统计
    [ObservableProperty] private string _ch1Stats = "";
    [ObservableProperty] private string _ch2Stats = "";
    [ObservableProperty] private string _ch3Stats = "";
    [ObservableProperty] private string _ch4Stats = "";

    // 回放相关属性
    [ObservableProperty] private string _replayStatusText = "未加载文件";
    [ObservableProperty] private bool _isReplayPlaying;
    [ObservableProperty] private bool _isReplayPaused;
    [ObservableProperty] private bool _hasReplayData;
    [ObservableProperty] private string _replayFileName = "";
    [ObservableProperty] private int _replayTotalFrames;
    [ObservableProperty] private int _replayCurrentFrame;
    [ObservableProperty] private string _replayPlayButtonText = "▶ 播放";
    [ObservableProperty] private double _replaySpeed = 1.0;

    public PlotModel PlotModel { get; }

    partial void OnReplaySpeedChanged(double value)
    {
        _replayPlayer.SpeedMultiplier = value;
    }

    private class ChannelConfig
    {
        public uint CobId;
        public int StartByte;
        public int EndByte;
        public bool Enabled;
        public bool UseRightAxis;
        public bool IsSigned;
        public double Scale = 1.0;
        public double Offset;
        public string Alias = "";
    }

    private readonly record struct PendingPoint(
        int ChannelIndex,
        double Value,
        DateTime Timestamp,
        uint CobId,
        int StartByte,
        int EndByte,
        bool IsSigned,
        bool UseRightAxis,
        double Scale,
        double Offset);

    private readonly record struct TrendSample(
        long SampleIndex,
        DateTime Timestamp,
        int ChannelIndex,
        double Value,
        uint CobId,
        int StartByte,
        int EndByte,
        bool IsSigned,
        bool UseRightAxis,
        double Scale,
        double Offset);

    private sealed class TrendSampleRingBuffer
    {
        private readonly TrendSample[] _buf;
        private int _head;
        private int _count;

        public TrendSampleRingBuffer(int capacity) => _buf = new TrendSample[capacity];
        public int Count => _count;

        public void Add(TrendSample sample)
        {
            _buf[_head] = sample;
            _head = (_head + 1) % _buf.Length;
            if (_count < _buf.Length) _count++;
        }

        public List<TrendSample> ToList()
        {
            var result = new List<TrendSample>(_count);
            int start = (_head - _count + _buf.Length) % _buf.Length;
            for (int i = 0; i < _count; i++)
                result.Add(_buf[(start + i) % _buf.Length]);
            return result;
        }

        public void Clear()
        {
            _head = 0;
            _count = 0;
        }
    }

    public FrameTrendViewModel(ICanBus canBus)
    {
        _canBus = canBus;
        _replayPlayer = new FrameReplayPlayer(frame => OnFrameReceived(frame));
        _replayPlayer.ProgressChanged += OnReplayProgressChanged;

        var colors = new[] { OxyColors.DodgerBlue, OxyColors.Red, OxyColors.Green, OxyColors.Orange };
        var titles = new[] { "通道1(左轴)", "通道2(左轴)", "通道3(右轴)", "通道4(右轴)" };
        for (int i = 0; i < 4; i++)
        {
            _series[i] = new LineSeries { Color = colors[i], StrokeThickness = 2, Title = titles[i], YAxisKey = i < 2 ? LeftAxisKey : RightAxisKey, Decimator = Decimator.Decimate };
            _configs[i] = new ChannelConfig();
        }
        PlotModel = new PlotModel
        {
            Axes = {
                new LinearAxis { Position = AxisPosition.Bottom, Title = "样本点" },
                new LinearAxis { Position = AxisPosition.Left, Title = "数值(左轴)", Key = LeftAxisKey },
                new LinearAxis { Position = AxisPosition.Right, Title = "数值(右轴)", Key = RightAxisKey }
            }
        };
        foreach (var s in _series) PlotModel.Series.Add(s);

        // 监听 X 轴变化：用户缩放/平移时取消自动滚动
        PlotModel.Axes[0].AxisChanged += (_, args) =>
        {
            if (_settingAxis || args.ChangeType != AxisChangeTypes.Reset) return;
            AutoScroll = false;
        };
    }

    public event Action? ChannelConfigRequested;

    // ========== 回放命令 ==========

    [RelayCommand]
    private void OpenChannelConfig() => ChannelConfigRequested?.Invoke();

    [RelayCommand]
    private void LoadReplayFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "数据文件|*.txt;*.csv|所有文件|*.*",
            Title = "选择回放数据文件"
        };

        if (dlg.ShowDialog() == true)
        {
            if (_replayPlayer.LoadFromFile(dlg.FileName))
            {
                HasReplayData = true;
                ReplayFileName = _replayPlayer.FileName ?? "";
                ReplayTotalFrames = _replayPlayer.TotalFrames;
                ReplayCurrentFrame = 0;
                ReplayStatusText = $"已加载 {ReplayTotalFrames} 帧";
            }
            else
            {
                ReplayStatusText = "文件加载失败";
            }
        }
    }

    private void ResetReplayState(string statusText)
    {
        IsReplayPlaying = false;
        IsReplayPaused = false;
        ReplayPlayButtonText = "▶ 播放";
        ReplayCurrentFrame = 0;
        ReplayStatusText = statusText;
    }

    [RelayCommand]
    private void CloseReplayFile()
    {
        _replayPlayer.Stop();
        HasReplayData = false;
        ReplayFileName = string.Empty;
        ReplayTotalFrames = 0;
        ResetReplayState("未加载文件");
    }

    [RelayCommand]
    private void ReplayPlay()
    {
        if (!HasReplayData) return;

        if (_replayPlayer.IsPaused)
        {
            _replayPlayer.Play();
            IsReplayPlaying = true;
            IsReplayPaused = false;
            ReplayPlayButtonText = "⏸ 暂停";
            ReplayStatusText = $"回放中...";
        }
        else if (_replayPlayer.IsPlaying)
        {
            _replayPlayer.Pause();
            IsReplayPaused = true;
            ReplayPlayButtonText = "▶ 播放";
            ReplayStatusText = $"已暂停 ({_replayPlayer.CurrentIndex}/{_replayPlayer.TotalFrames})";
        }
        else
        {
            _replayPlayer.Play();
            IsReplayPlaying = true;
            IsReplayPaused = false;
            ReplayPlayButtonText = "⏸ 暂停";
            ReplayStatusText = $"回放中...";
        }
    }

    [RelayCommand]
    private void ReplayStop()
    {
        _replayPlayer.Stop();
        ResetReplayState($"已停止 (0/{ReplayTotalFrames})");
    }

    private void OnReplayProgressChanged()
    {
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            ReplayCurrentFrame = _replayPlayer.CurrentIndex;
            if (_replayPlayer.IsPlaying && !_replayPlayer.IsPaused)
                ReplayStatusText = $"回放中 ({_replayPlayer.CurrentIndex}/{_replayPlayer.TotalFrames})";

            if (!_replayPlayer.IsPlaying && _replayPlayer.TotalFrames > 0 && _replayPlayer.CurrentIndex >= _replayPlayer.TotalFrames)
            {
                IsReplayPlaying = false;
                IsReplayPaused = false;
                ReplayPlayButtonText = "▶ 播放";
                ReplayStatusText = $"回放完成 ({_replayPlayer.TotalFrames} 帧)";
            }
        });
    }

    [RelayCommand]
    private void Start()
    {
        if (IsRunning) return;

        _canBus.FrameReceived -= OnFrameReceived;
        try
        {
            var inputs = new[]
            {
                (Enable1, CobId1, StartByte1, EndByte1, UseRightAxis1, IsSigned1, Scale1, Offset1, Alias1),
                (Enable2, CobId2, StartByte2, EndByte2, UseRightAxis2, IsSigned2, Scale2, Offset2, Alias2),
                (Enable3, CobId3, StartByte3, EndByte3, UseRightAxis3, IsSigned3, Scale3, Offset3, Alias3),
                (Enable4, CobId4, StartByte4, EndByte4, UseRightAxis4, IsSigned4, Scale4, Offset4, Alias4)
            };

            for (int i = 0; i < 4; i++)
            {
                if (!inputs[i].Item1 || string.IsNullOrWhiteSpace(inputs[i].Item2)) { _configs[i].Enabled = false; continue; }

                var cobText = inputs[i].Item2.Trim();
                if (cobText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) cobText = cobText[2..];
                if (!uint.TryParse(cobText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cobId))
                {
                    StatusText = $"通道{i + 1} COB-ID 格式错误";
                    return;
                }
                if (!int.TryParse(inputs[i].Item3.Trim(), out var startByte) || !int.TryParse(inputs[i].Item4.Trim(), out var endByte))
                {
                    StatusText = $"通道{i + 1} 字节范围格式错误";
                    return;
                }
                if (!TryParseDouble(inputs[i].Item7, out var scale))
                {
                    StatusText = $"通道{i + 1} Scale 格式错误";
                    return;
                }
                if (!TryParseDouble(inputs[i].Item8, out var offset))
                {
                    StatusText = $"通道{i + 1} Offset 格式错误";
                    return;
                }

                _configs[i].CobId = cobId;
                _configs[i].StartByte = startByte;
                _configs[i].EndByte = endByte;
                if (_configs[i].StartByte < 0 || _configs[i].EndByte > 7 || _configs[i].StartByte > _configs[i].EndByte)
                { StatusText = $"通道{i + 1}字节范围错误"; return; }
                _configs[i].UseRightAxis = inputs[i].Item5;
                _configs[i].IsSigned = inputs[i].Item6;
                _configs[i].Scale = scale;
                _configs[i].Offset = offset;
                _configs[i].Alias = inputs[i].Item9?.Trim() ?? "";
                _configs[i].Enabled = true;

                _series[i].YAxisKey = _configs[i].UseRightAxis ? RightAxisKey : LeftAxisKey;
                _series[i].Title = $"通道{i + 1}" + (_configs[i].UseRightAxis ? "(右轴)" : "(左轴)");
            }

            lock (_pendingPointsLock)
            {
                _pendingPoints.Clear();
            }

            for (int i = 0; i < 4; i++) _lastSampleTimes[i] = DateTime.MinValue;
            ((LinearAxis)PlotModel.Axes[1]).Reset();
            ((LinearAxis)PlotModel.Axes[2]).Reset();
            PlotModel.InvalidatePlot(true);
            _canBus.FrameReceived += OnFrameReceived;
            StartFlushLoop();
            IsRunning = true;
            StatusText = "监控中";

            if (HasReplayData)
            {
                _replayPlayer.Play();
                IsReplayPlaying = true;
                IsReplayPaused = false;
                ReplayPlayButtonText = "⏸ 暂停";
                ReplayStatusText = "回放中...";
            }
        }
        catch { StatusText = "参数格式错误"; }
    }

    [RelayCommand]
    private async Task Stop()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        await StopFlushLoopAsync();
        FlushPendingPoints();

        if (HasReplayData)
        {
            _replayPlayer.Stop();
            ResetReplayState($"已停止 (0/{ReplayTotalFrames})");
        }

        IsRunning = false;
        StatusText = "已停止";
    }

    [RelayCommand]
    private void Clear()
    {
        lock (_pendingPointsLock)
        {
            _pendingPoints.Clear();
        }

        lock (_sessionSamplesLock)
        {
            _sessionSamples.Clear();
            _csvSampleCount = 0;
        }

        lock (_chartSamplesLock)
        {
            _chartSamples.Clear();
        }

        foreach (var s in _series) s.Points.Clear();
        _sampleCount = 0;
        for (int i = 0; i < 4; i++) UpdateIncrementalStatsClear(i);
        ClearChannelStats();
        PlotModel.InvalidatePlot(true);
        StatusText = IsRunning ? "监控中" : "已清空";
    }

    [RelayCommand]
    private void AutoFit()
    {
        var leftValues = new List<double>(800);
        var rightValues = new List<double>(800);
        var xAxis = (LinearAxis)PlotModel.Axes[0];
        var leftAxis = (LinearAxis)PlotModel.Axes[1];
        var rightAxis = (LinearAxis)PlotModel.Axes[2];

        double minX = double.MaxValue;
        double maxX = double.MinValue;

        foreach (var series in _series)
        {
            foreach (var p in series.Points)
            {
                if (series.YAxisKey == RightAxisKey) rightValues.Add(p.Y);
                else leftValues.Add(p.Y);

                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
            }
        }

        _settingAxis = true;
        try
        {
            ApplyAxisRange(leftAxis, leftValues);
            ApplyAxisRange(rightAxis, rightValues);

            xAxis.Zoom(Math.Max(0, _sampleCount - MaxPoints), _sampleCount);
            AutoScroll = true;
            PlotModel.InvalidatePlot(true);
        }
        finally
        {
            _settingAxis = false;
        }
    }

    [RelayCommand]
    private void ExportDecodedCsv(string filePath)
    {
        FlushPendingPoints();

        List<TrendSample> snapshot;
        lock (_sessionSamplesLock)
        {
            snapshot = _sessionSamples.ToList();
        }

        if (snapshot.Count == 0)
        {
            StatusText = "没有可导出的解码数据";
            return;
        }

        try
        {
            using var writer = new StreamWriter(filePath, append: false, Encoding.UTF8);
            WriteCsvRow(writer, ["样本点", "时间戳", "通道", "COB-ID", "起始字节", "结束字节", "有符号", "左右轴", "Scale", "Offset", "数值"]);

            foreach (var sample in snapshot)
            {
                WriteCsvRow(writer,
                [
                    sample.SampleIndex.ToString(CultureInfo.InvariantCulture),
                    sample.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                    $"通道{sample.ChannelIndex + 1}",
                    $"0x{sample.CobId:X3}",
                    sample.StartByte.ToString(CultureInfo.InvariantCulture),
                    sample.EndByte.ToString(CultureInfo.InvariantCulture),
                    sample.IsSigned ? "是" : "否",
                    sample.UseRightAxis ? "右轴" : "左轴",
                    sample.Scale.ToString(CultureInfo.InvariantCulture),
                    sample.Offset.ToString(CultureInfo.InvariantCulture),
                    sample.Value.ToString(CultureInfo.InvariantCulture),
                ]);
            }

            StatusText = $"已导出 {snapshot.Count} 个解码点到 {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出解码数据失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportCurrentViewImage(string filePath)
    {
        FlushPendingPoints();

        try
        {
            var exportModel = ClonePlotModelWithStats(PlotModel);
            ExportPlotModelToPng(exportModel, filePath);
            StatusText = $"已导出当前曲线图到 {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出曲线图失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportAllDataImage(string filePath)
    {
        FlushPendingPoints();

        List<TrendSample> snapshot;
        lock (_chartSamplesLock)
        {
            snapshot = _chartSamples.ToList();
        }

        if (snapshot.Count == 0)
        {
            StatusText = "没有可导出的曲线数据";
            return;
        }

        try
        {
            var exportModel = CreateAllDataExportPlotModel(snapshot);
            ExportPlotModelToPng(exportModel, filePath);
            StatusText = $"已导出全部曲线图到 {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出全部曲线图失败: {ex.Message}";
        }
    }

    private PlotModel CreateAllDataExportPlotModel(IReadOnlyList<TrendSample> samples)
    {
        var model = new PlotModel
        {
            Title = "帧数据曲线监控",
            Axes =
            {
                new LinearAxis { Position = AxisPosition.Bottom, Title = "样本点" },
                new LinearAxis { Position = AxisPosition.Left, Title = "数值(左轴)", Key = LeftAxisKey },
                new LinearAxis { Position = AxisPosition.Right, Title = "数值(右轴)", Key = RightAxisKey }
            }
        };

        var colors = new[] { OxyColors.DodgerBlue, OxyColors.Red, OxyColors.Green, OxyColors.Orange };
        for (int ch = 0; ch < 4; ch++)
        {
            AddExportSeries(model, samples, ch, useRightAxis: false, colors[ch]);
            AddExportSeries(model, samples, ch, useRightAxis: true, colors[ch]);
        }

        ApplyExportAxisRanges(model, samples);
        AddStatisticsAnnotation(model, samples);
        return model;
    }

    private static void AddExportSeries(PlotModel model, IReadOnlyList<TrendSample> samples, int channelIndex, bool useRightAxis, OxyColor color)
    {
        var channelSamples = samples.Where(s => s.ChannelIndex == channelIndex && s.UseRightAxis == useRightAxis).ToList();
        if (channelSamples.Count == 0) return;

        var series = new LineSeries
        {
            Color = color,
            StrokeThickness = 2,
            Title = $"通道{channelIndex + 1}" + (useRightAxis ? "(右轴)" : "(左轴)"),
            YAxisKey = useRightAxis ? RightAxisKey : LeftAxisKey,
            Decimator = Decimator.Decimate
        };

        foreach (var sample in channelSamples)
            series.Points.Add(new DataPoint(sample.SampleIndex, sample.Value));

        model.Series.Add(series);
    }

    private void ApplyExportAxisRanges(PlotModel model, IReadOnlyList<TrendSample> samples)
    {
        var xAxis = (LinearAxis)model.Axes[0];
        var leftAxis = (LinearAxis)model.Axes[1];
        var rightAxis = (LinearAxis)model.Axes[2];

        var minX = samples.Min(s => s.SampleIndex);
        var maxX = samples.Max(s => s.SampleIndex);
        xAxis.Zoom(minX, Math.Max(minX + 1, maxX));

        ApplyAxisRange(leftAxis, samples.Where(s => !s.UseRightAxis).Select(s => s.Value).ToList());
        ApplyAxisRange(rightAxis, samples.Where(s => s.UseRightAxis).Select(s => s.Value).ToList());
    }

    private void AddStatisticsAnnotation(PlotModel model, IReadOnlyList<TrendSample> samples)
    {
        var statsLines = new List<string>();

        for (int ch = 0; ch < 4; ch++)
        {
            var chSamples = samples.Where(s => s.ChannelIndex == ch).ToList();
            if (chSamples.Count == 0) continue;

            var values = chSamples.Select(s => s.Value).ToList();
            var min = values.Min();
            var max = values.Max();
            var avg = values.Average();
            var axis = chSamples[0].UseRightAxis ? "右" : "左";
            var name = string.IsNullOrWhiteSpace(_configs[ch].Alias) ? $"CH{ch + 1}" : _configs[ch].Alias;
            statsLines.Add($"{name}({axis}) min:{min:F2}  max:{max:F2}  avg:{avg:F2}");
        }

        if (statsLines.Count > 0)
        {
            model.Subtitle = string.Join(" | ", statsLines);
        }
    }

    private PlotModel ClonePlotModelWithStats(PlotModel source)
    {
        var statsLines = new List<string>();
        for (int ch = 0; ch < 4; ch++)
        {
            if (_chCount[ch] == 0) continue;
            var axis = _configs[ch].UseRightAxis ? "右" : "左";
            var name = string.IsNullOrWhiteSpace(_configs[ch].Alias) ? $"CH{ch + 1}" : _configs[ch].Alias;
            statsLines.Add($"{name}({axis}) min:{_chMin[ch]:F2}  max:{_chMax[ch]:F2}  avg:{_chSum[ch] / _chCount[ch]:F2}");
        }

        source.Title = "帧数据曲线监控";
        source.Subtitle = statsLines.Count > 0 ? string.Join(" | ", statsLines) : null;

        return source;
    }

    private static void ExportPlotModelToPng(PlotModel model, string filePath)
    {
        var originalBackground = model.Background;
        try
        {
            model.Background = OxyColors.White;
            OxyPlot.Wpf.PngExporter.Export(model, filePath, 1400, 800, 96);
        }
        finally
        {
            model.Background = originalBackground;
        }
    }

    private static void WriteCsvRow(TextWriter writer, IEnumerable<string> columns)
    {
        writer.WriteLine(string.Join(",", columns.Select(EscapeCsv)));
    }

    private static string EscapeCsv(string? value)
    {
        var normalized = SanitizeText(value);
        if (normalized.Length == 0)
            return string.Empty;

        bool needsQuotes = normalized.Contains(',')
                           || normalized.Contains('"')
                           || normalized.Contains('\r')
                           || normalized.Contains('\n');

        if (!needsQuotes)
            return normalized;

        return "\"" + normalized.Replace("\"", "\"\"") + "\"";
    }

    private static string SanitizeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value.TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000');
    }

    private void AppendSessionSample(PendingPoint point)
    {
        lock (_sessionSamplesLock)
        {
            _sessionSamples.Add(new TrendSample(
                _csvSampleCount++,
                point.Timestamp,
                point.ChannelIndex,
                point.Value,
                point.CobId,
                point.StartByte,
                point.EndByte,
                point.IsSigned,
                point.UseRightAxis,
                point.Scale,
                point.Offset));
        }
    }

    private void AppendChartSample(PendingPoint point, long sampleIndex)
    {
        lock (_chartSamplesLock)
        {
            _chartSamples.Add(new TrendSample(
                sampleIndex,
                point.Timestamp,
                point.ChannelIndex,
                point.Value,
                point.CobId,
                point.StartByte,
                point.EndByte,
                point.IsSigned,
                point.UseRightAxis,
                point.Scale,
                point.Offset));
        }
    }

    private void OnFrameReceived(CanFrame frame)
    {
        if (!IsRunning) return;
        var now = DateTime.Now;

        for (int ch = 0; ch < 4; ch++)
        {
            var config = _configs[ch];
            if (!config.Enabled || frame.Id != config.CobId) continue;

            int len = config.EndByte - config.StartByte + 1;
            if (len < 1 || len > 8 || frame.DataLength < config.EndByte + 1) continue;

            var value = DecodeEngineeringValue(frame, config, len);
            var point = new PendingPoint(
                ch,
                value,
                now,
                config.CobId,
                config.StartByte,
                config.EndByte,
                config.IsSigned,
                config.UseRightAxis,
                config.Scale,
                config.Offset);

            if (SaveAllDecodedFramesToCsv)
                AppendSessionSample(point);

            lock (_samplingLock)
            {
                if ((now - _lastSampleTimes[ch]).TotalMilliseconds < SampleIntervalMs) continue;
                _lastSampleTimes[ch] = now;
            }

            if (!SaveAllDecodedFramesToCsv)
                AppendSessionSample(point);

            lock (_pendingPointsLock)
            {
                _pendingPoints.Enqueue(point);
            }
        }
    }

    private void StartFlushLoop()
    {
        if (_flushRunning) return;
        _flushRunning = true;
        _flushCts = new CancellationTokenSource();
        _flushTask = RunFlushLoopAsync(_flushCts.Token);
    }

    private async Task StopFlushLoopAsync()
    {
        if (!_flushRunning) return;
        _flushCts.Cancel();
        try { await _flushTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        _flushRunning = false;
    }

    private async Task RunFlushLoopAsync(CancellationToken ct)
    {
        // 后台线程定时器，替代原来的 DispatcherTimer
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await _flushGate.WaitAsync(ct).ConfigureAwait(false);
                // 1. 后台线程：排空 pending 队列 + 构建 DataPoint + 统计
                int maxSample;
                string[] statTexts;
                List<DataPoint>[] chPts;
                try
                {
                    lock (_pendingPointsLock)
                    {
                        if (_pendingPoints.Count == 0) { _flushGate.Release(); continue; }
                        _flushBatch.Clear();
                        _flushBatch.AddRange(_pendingPoints);
                        _pendingPoints.Clear();
                    }

                    for (int i = 0; i < 4; i++) _chPointLists[i].Clear();

                    maxSample = _sampleCount;
                    foreach (var point in _flushBatch)
                    {
                        _chPointLists[point.ChannelIndex].Add(new DataPoint(maxSample, point.Value));
                        AppendChartSample(point, maxSample);
                        maxSample++;
                    }
                    _sampleCount = maxSample;

                    statTexts = new string[4];
                    var anyData = false;
                    for (int ch = 0; ch < 4; ch++)
                    {
                        var pts = _chPointLists[ch];
                        if (pts.Count == 0) continue;
                        anyData = true;
                        lock (_statsLock)
                        {
                            IncrementalStatsAdd(ch, pts);
                            statTexts[ch] = FormatChannelStat(ch);
                        }
                    }

                    if (!anyData) { _flushGate.Release(); continue; }

                    chPts = new List<DataPoint>[4];
                    for (int i = 0; i < 4; i++)
                        chPts[i] = _chPointLists[i].ToList();
                }
                finally
                {
                    _flushGate.Release();
                }

                // 2. UI 线程：更新 series + 降采样/EMA + 刷新图表（门控已释放，不阻塞 UI）
                var sampleCountSnapshot = maxSample;
                var chPtsCapture = chPts;
                var statTextsCapture = statTexts;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    for (int ch = 0; ch < 4; ch++)
                    {
                        var pts = chPtsCapture[ch];
                        if (pts.Count == 0) continue;

                        var series = _series[ch];
                        int totalAfter = series.Points.Count + pts.Count;

                        if (totalAfter > MaxPoints)
                        {
                            int removeCount = totalAfter - MaxPoints;
                            if (removeCount >= series.Points.Count)
                            {
                                series.Points.Clear();
                                lock (_statsLock) UpdateIncrementalStatsClear(ch);
                            }
                            else
                            {
                                lock (_statsLock)
                                {
                                    for (int i = 0; i < removeCount; i++)
                                        UpdateIncrementalStatsRemove(ch, ((List<DataPoint>)series.Points)[i].Y);
                                }
                                ((List<DataPoint>)series.Points).RemoveRange(0, removeCount);
                            }
                        }

                        series.Points.AddRange(pts);

                        if (SmoothDisplay && series.Points.Count > DecimationTargetWidth)
                        {
                            DecimateDataPoints((List<DataPoint>)series.Points, DecimationTargetWidth);
                            ApplyEmaDataPoints((List<DataPoint>)series.Points, 0.2);
                        }

                        SetChannelStat(ch, statTextsCapture[ch]);
                    }

                    if (AutoScroll && PlotModel.Axes[0] is LinearAxis xAxis)
                    {
                        _settingAxis = true;
                        xAxis.Zoom(Math.Max(0, sampleCountSnapshot - MaxPoints), sampleCountSnapshot);
                        _settingAxis = false;
                    }

                    if ((DateTime.UtcNow - _lastInvalidateUtc).TotalMilliseconds >= 33)
                    {
                        PlotModel.InvalidatePlot(false);
                        _lastInvalidateUtc = DateTime.UtcNow;
                    }
                });
            }
        }
        catch (OperationCanceledException) { }
    }

    private const int DecimationTargetWidth = 1000;

    private static void DecimateDataPoints(List<DataPoint> source, int targetWidth)
    {
        int count = source.Count;
        if (count <= targetWidth) return;

        int step = count / targetWidth;
        var decimated = new List<DataPoint>(targetWidth);

        for (int col = 0; col < targetWidth; col++)
        {
            int start = col * step;
            int end = col < targetWidth - 1 ? start + step : count;
            if (start >= count) break;
            // 取桶内最后一个点
            decimated.Add(source[end - 1]);
        }

        source.Clear();
        source.AddRange(decimated);
    }

    private static void ApplyEmaDataPoints(List<DataPoint> points, double alpha)
    {
        if (points.Count < 2) return;
        double ema = points[0].Y;
        for (int i = 1; i < points.Count; i++)
        {
            ema = alpha * points[i].Y + (1.0 - alpha) * ema;
            points[i] = new DataPoint(points[i].X, ema);
        }
    }

    private void FlushPendingPoints()
    {
        _flushGate.Wait();
        try
        {
            lock (_pendingPointsLock)
            {
                if (_pendingPoints.Count == 0) return;
                _flushBatch.Clear();
                _flushBatch.AddRange(_pendingPoints);
                _pendingPoints.Clear();
            }

            // 从 PendingPoints 构建每个通道的新增数据点
            for (int i = 0; i < 4; i++) _chPointLists[i].Clear();
            var chPoints = _chPointLists;

            int maxSample = _sampleCount;
            foreach (var point in _flushBatch)
            {
                chPoints[point.ChannelIndex].Add(new DataPoint(maxSample, point.Value));
                AppendChartSample(point, maxSample);
                maxSample++;
            }
            _sampleCount = maxSample;
        }
        finally
        {
            _flushGate.Release();
        }

        // 以下操作在 UI 线程（本方法调用者保证），无需门控
        bool anyData = false;
        for (int ch = 0; ch < 4; ch++)
        {
            var pts = _chPointLists[ch];
            if (pts.Count == 0) continue;
            anyData = true;

            var series = _series[ch];
            int totalAfter = series.Points.Count + pts.Count;

            if (totalAfter > MaxPoints)
            {
                int removeCount = totalAfter - MaxPoints;
                if (removeCount >= series.Points.Count)
                {
                    series.Points.Clear();
                    UpdateIncrementalStatsClear(ch);
                }
                else
                {
                    for (int i = 0; i < removeCount; i++)
                        UpdateIncrementalStatsRemove(ch, ((List<DataPoint>)series.Points)[i].Y);
                    ((List<DataPoint>)series.Points).RemoveRange(0, removeCount);
                }
            }

            series.Points.AddRange(pts);
            lock (_statsLock) { IncrementalStatsAdd(ch, pts); }
            SetChannelStat(ch, FormatChannelStat(ch));

            // 平滑模式：追加完新点后，对全量数据降采样 + EMA
            if (SmoothDisplay && series.Points.Count > DecimationTargetWidth)
            {
                DecimateDataPoints((List<DataPoint>)series.Points, DecimationTargetWidth);
                ApplyEmaDataPoints((List<DataPoint>)series.Points, 0.2);
            }
        }

        if (AutoScroll && PlotModel.Axes[0] is LinearAxis xAxis)
        {
            _settingAxis = true;
            xAxis.Zoom(Math.Max(0, _sampleCount - MaxPoints), _sampleCount);
            _settingAxis = false;
        }

        if (anyData && (DateTime.UtcNow - _lastInvalidateUtc).TotalMilliseconds >= 33)
        {
            PlotModel.InvalidatePlot(false);
            _lastInvalidateUtc = DateTime.UtcNow;
        }
    }

    private void IncrementalStatsAdd(int ch, List<DataPoint> pts)
    {
        foreach (var p in pts)
        {
            _chSum[ch] += p.Y;
            _chCount[ch]++;
            if (_chCount[ch] == 1 || p.Y < _chMin[ch]) _chMin[ch] = p.Y;
            if (_chCount[ch] == 1 || p.Y > _chMax[ch]) _chMax[ch] = p.Y;
        }
    }

    private void UpdateIncrementalStatsRemove(int ch, double removedY)
    {
        if (_chCount[ch] <= 0) return;
        _chSum[ch] -= removedY;
        _chCount[ch]--;
    }

    private void UpdateIncrementalStatsClear(int ch)
    {
        _chSum[ch] = 0;
        _chCount[ch] = 0;
        _chMin[ch] = _chMax[ch] = 0;
    }

    private string FormatChannelStat(int ch)
    {
        if (_chCount[ch] == 0) return "";
        string axis = _configs[ch].UseRightAxis ? "右" : "左";
        string name = string.IsNullOrWhiteSpace(_configs[ch].Alias) ? $"CH{ch + 1}" : _configs[ch].Alias;
        return $"{name}({axis}) min:{_chMin[ch]:F2}  max:{_chMax[ch]:F2}  avg:{_chSum[ch] / _chCount[ch]:F2}";
    }

    private void SetChannelStat(int index, string text)
    {
        switch (index)
        {
            case 0: Ch1Stats = text; break;
            case 1: Ch2Stats = text; break;
            case 2: Ch3Stats = text; break;
            case 3: Ch4Stats = text; break;
        }

        // 更新图例标题
        _series[index].Title = string.IsNullOrEmpty(text) ? _series[index].Title.Split(' ')[0] : $"{_series[index].Title.Split(' ')[0]} {text}";
    }

    private void ClearChannelStats()
    {
        Ch1Stats = Ch2Stats = Ch3Stats = Ch4Stats = "";
    }

    public void Dispose()
    {
        _replayPlayer.Stop();
        _replayPlayer.ProgressChanged -= OnReplayProgressChanged;
        _canBus.FrameReceived -= OnFrameReceived;
        _flushCts.Cancel();
        try { _flushTask.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        _flushCts.Dispose();
        FlushPendingPoints();
    }

    private bool TryComputeRange(List<double> values, out double min, out double max)
    {
        min = 0;
        max = 0;
        if (values.Count == 0) return false;

        values.Sort();
        if (RobustAutoFit && values.Count >= 20)
        {
            min = Percentile(values, 0.01);
            max = Percentile(values, 0.99);
            if (max <= min)
            {
                min = values[0];
                max = values[^1];
            }
        }
        else
        {
            min = values[0];
            max = values[^1];
        }

        return true;
    }

    private void ApplyAxisRange(LinearAxis axis, List<double> values)
    {
        if (!TryComputeRange(values, out var min, out var max)) return;
        var range = max - min;
        var margin = range > 0 ? range * 0.1 : Math.Abs(min) * 0.1 + 1;
        axis.Zoom(min - margin, max + margin);
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double p)
    {
        if (sortedValues.Count == 1) return sortedValues[0];

        var position = p * (sortedValues.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper) return sortedValues[lower];

        var weight = position - lower;
        return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * weight;
    }

    private static bool TryParseDouble(string text, out double value)
    {
        var trimmed = text.Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
               double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static double DecodeEngineeringValue(CanFrame frame, ChannelConfig config, int len)
    {
        ulong raw = 0;
        for (int i = 0; i < len; i++)
            raw |= (ulong)frame.GetByte(config.StartByte + i) << (i * 8);

        double baseValue;
        if (config.IsSigned)
        {
            var signedValue = len switch
            {
                1 => unchecked((sbyte)raw),
                2 => unchecked((short)raw),
                4 => unchecked((int)raw),
                8 => unchecked((long)raw),
                _ => SignExtend(raw, len * 8)
            };
            baseValue = signedValue;
        }
        else
        {
            baseValue = raw;
        }

        return baseValue * config.Scale + config.Offset;
    }

    private static long SignExtend(ulong value, int bitWidth)
    {
        if (bitWidth <= 0) return 0;
        if (bitWidth >= 64) return unchecked((long)value);

        var signMask = 1UL << (bitWidth - 1);
        var valueMask = (1UL << bitWidth) - 1;
        value &= valueMask;
        if ((value & signMask) == 0) return (long)value;

        var extended = value | ~valueMask;
        return unchecked((long)extended);
    }
}
