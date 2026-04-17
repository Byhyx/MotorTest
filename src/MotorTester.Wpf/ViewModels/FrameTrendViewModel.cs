using System.Globalization;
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
    private readonly DispatcherTimer _flushTimer;
    private readonly object _pendingPointsLock = new();
    private readonly Queue<PendingPoint> _pendingPoints = new();
    private int _sampleCount;

    [ObservableProperty] private bool _enable1 = true;
    [ObservableProperty] private string _cobId1 = "180";
    [ObservableProperty] private string _startByte1 = "0";
    [ObservableProperty] private string _endByte1 = "3";
    [ObservableProperty] private bool _useRightAxis1;
    [ObservableProperty] private bool _isSigned1 = true;
    [ObservableProperty] private string _scale1 = "1";
    [ObservableProperty] private string _offset1 = "0";
    [ObservableProperty] private bool _enable2;
    [ObservableProperty] private string _cobId2 = "181";
    [ObservableProperty] private string _startByte2 = "0";
    [ObservableProperty] private string _endByte2 = "3";
    [ObservableProperty] private bool _useRightAxis2;
    [ObservableProperty] private bool _isSigned2 = true;
    [ObservableProperty] private string _scale2 = "1";
    [ObservableProperty] private string _offset2 = "0";
    [ObservableProperty] private bool _enable3;
    [ObservableProperty] private string _cobId3 = "182";
    [ObservableProperty] private string _startByte3 = "0";
    [ObservableProperty] private string _endByte3 = "3";
    [ObservableProperty] private bool _useRightAxis3 = true;
    [ObservableProperty] private bool _isSigned3 = true;
    [ObservableProperty] private string _scale3 = "1";
    [ObservableProperty] private string _offset3 = "0";
    [ObservableProperty] private bool _enable4;
    [ObservableProperty] private string _cobId4 = "183";
    [ObservableProperty] private string _startByte4 = "0";
    [ObservableProperty] private string _endByte4 = "3";
    [ObservableProperty] private bool _useRightAxis4 = true;
    [ObservableProperty] private bool _isSigned4 = true;
    [ObservableProperty] private string _scale4 = "1";
    [ObservableProperty] private string _offset4 = "0";
    [ObservableProperty] private int _sampleIntervalMs = 100;
    [ObservableProperty] private string _statusText = "未启动";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private bool _robustAutoFit = true;

    public PlotModel PlotModel { get; }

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
    }

    private readonly record struct PendingPoint(int ChannelIndex, double Value);

    public FrameTrendViewModel(ICanBus canBus)
    {
        _canBus = canBus;
        var colors = new[] { OxyColors.DodgerBlue, OxyColors.Red, OxyColors.Green, OxyColors.Orange };
        var titles = new[] { "通道1(左轴)", "通道2(左轴)", "通道3(右轴)", "通道4(右轴)" };
        for (int i = 0; i < 4; i++)
        {
            _series[i] = new LineSeries { Color = colors[i], StrokeThickness = 2, Title = titles[i], YAxisKey = i < 2 ? LeftAxisKey : RightAxisKey };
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

        _flushTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _flushTimer.Tick += (_, _) => FlushPendingPoints();
    }

    [RelayCommand]
    private void Start()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        try
        {
            var inputs = new[]
            {
                (Enable1, CobId1, StartByte1, EndByte1, UseRightAxis1, IsSigned1, Scale1, Offset1),
                (Enable2, CobId2, StartByte2, EndByte2, UseRightAxis2, IsSigned2, Scale2, Offset2),
                (Enable3, CobId3, StartByte3, EndByte3, UseRightAxis3, IsSigned3, Scale3, Offset3),
                (Enable4, CobId4, StartByte4, EndByte4, UseRightAxis4, IsSigned4, Scale4, Offset4)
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
                _configs[i].Enabled = true;

                _series[i].YAxisKey = _configs[i].UseRightAxis ? RightAxisKey : LeftAxisKey;
                _series[i].Title = _configs[i].UseRightAxis ? $"通道{i + 1}(右轴)" : $"通道{i + 1}(左轴)";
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
            _flushTimer.Start();
            IsRunning = true;
            StatusText = "监控中";
        }
        catch { StatusText = "参数格式错误"; }
    }

    [RelayCommand]
    private void Stop()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        _flushTimer.Stop();
        FlushPendingPoints();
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

        foreach (var s in _series) s.Points.Clear();
        _sampleCount = 0;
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

        var xMinVisible = xAxis.ActualMinimum;
        var xMaxVisible = xAxis.ActualMaximum;
        var useVisibleWindow = !double.IsNaN(xMinVisible) &&
                               !double.IsNaN(xMaxVisible) &&
                               !double.IsInfinity(xMinVisible) &&
                               !double.IsInfinity(xMaxVisible) &&
                               xMinVisible < xMaxVisible;

        double minX = double.MaxValue;
        double maxX = double.MinValue;

        foreach (var series in _series)
        {
            foreach (var p in series.Points)
            {
                if (useVisibleWindow && (p.X < xMinVisible || p.X > xMaxVisible)) continue;

                if (series.YAxisKey == RightAxisKey) rightValues.Add(p.Y);
                else leftValues.Add(p.Y);

                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
            }
        }

        ApplyAxisRange(leftAxis, leftValues);
        ApplyAxisRange(rightAxis, rightValues);

        if (!useVisibleWindow && minX < maxX) xAxis.Zoom(minX, maxX);
        PlotModel.InvalidatePlot(true);
    }

    private void OnFrameReceived(CanFrame frame)
    {
        if (!IsRunning) return;
        var now = DateTime.Now;

        for (int ch = 0; ch < 4; ch++)
        {
            if (!_configs[ch].Enabled || frame.Id != _configs[ch].CobId) continue;
            if ((now - _lastSampleTimes[ch]).TotalMilliseconds < SampleIntervalMs) continue;
            _lastSampleTimes[ch] = now;

            int len = _configs[ch].EndByte - _configs[ch].StartByte + 1;
            if (len < 1 || len > 8 || frame.DataLength < _configs[ch].EndByte + 1) continue;
            var value = DecodeEngineeringValue(frame, _configs[ch], len);

            lock (_pendingPointsLock)
            {
                _pendingPoints.Enqueue(new PendingPoint(ch, value));
            }
        }
    }

    private void FlushPendingPoints()
    {
        List<PendingPoint>? batch = null;
        lock (_pendingPointsLock)
        {
            if (_pendingPoints.Count == 0) return;
            batch = new List<PendingPoint>(_pendingPoints.Count);
            while (_pendingPoints.Count > 0)
                batch.Add(_pendingPoints.Dequeue());
        }

        foreach (var point in batch)
        {
            _series[point.ChannelIndex].Points.Add(new DataPoint(_sampleCount, point.Value));
            if (_series[point.ChannelIndex].Points.Count > 500) _series[point.ChannelIndex].Points.RemoveAt(0);
            _sampleCount++;
        }

        if (AutoScroll && PlotModel.Axes[0] is LinearAxis xAxis)
        {
            xAxis.Minimum = Math.Max(0, _sampleCount - 500);
            xAxis.Maximum = _sampleCount;
        }

        PlotModel.InvalidatePlot(true);
    }

    public void Dispose()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        _flushTimer.Stop();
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
