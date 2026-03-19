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
    private readonly ICanBus _canBus;
    private readonly LineSeries[] _series = new LineSeries[4];
    private readonly ChannelConfig[] _configs = new ChannelConfig[4];
    private readonly DateTime[] _lastSampleTimes = new DateTime[4];
    private int _sampleCount;

    [ObservableProperty] private bool _enable1 = true;
    [ObservableProperty] private string _cobId1 = "180";
    [ObservableProperty] private string _startByte1 = "0";
    [ObservableProperty] private string _endByte1 = "3";
    [ObservableProperty] private bool _enable2;
    [ObservableProperty] private string _cobId2 = "181";
    [ObservableProperty] private string _startByte2 = "0";
    [ObservableProperty] private string _endByte2 = "3";
    [ObservableProperty] private bool _enable3;
    [ObservableProperty] private string _cobId3 = "182";
    [ObservableProperty] private string _startByte3 = "0";
    [ObservableProperty] private string _endByte3 = "3";
    [ObservableProperty] private bool _enable4;
    [ObservableProperty] private string _cobId4 = "183";
    [ObservableProperty] private string _startByte4 = "0";
    [ObservableProperty] private string _endByte4 = "3";
    [ObservableProperty] private int _sampleIntervalMs = 100;
    [ObservableProperty] private string _statusText = "未启动";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _autoScroll = true;

    public PlotModel PlotModel { get; }

    private class ChannelConfig
    {
        public uint CobId;
        public int StartByte;
        public int EndByte;
        public bool Enabled;
    }

    public FrameTrendViewModel(ICanBus canBus)
    {
        _canBus = canBus;
        var colors = new[] { OxyColors.DodgerBlue, OxyColors.Red, OxyColors.Green, OxyColors.Orange };
        var titles = new[] { "通道1(左轴)", "通道2(左轴)", "通道3(右轴)", "通道4(右轴)" };
        for (int i = 0; i < 4; i++)
        {
            _series[i] = new LineSeries { Color = colors[i], StrokeThickness = 2, Title = titles[i], YAxisKey = i < 2 ? "Left" : "Right" };
            _configs[i] = new ChannelConfig();
        }
        PlotModel = new PlotModel
        {
            Axes = {
                new LinearAxis { Position = AxisPosition.Bottom, Title = "样本点" },
                new LinearAxis { Position = AxisPosition.Left, Title = "数值(通道1/2)", Key = "Left" },
                new LinearAxis { Position = AxisPosition.Right, Title = "数值(通道3/4)", Key = "Right" }
            }
        };
        foreach (var s in _series) PlotModel.Series.Add(s);
    }

    [RelayCommand]
    private void Start()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        try
        {
            var inputs = new[] { (Enable1, CobId1, StartByte1, EndByte1), (Enable2, CobId2, StartByte2, EndByte2),
                                 (Enable3, CobId3, StartByte3, EndByte3), (Enable4, CobId4, StartByte4, EndByte4) };
            for (int i = 0; i < 4; i++)
            {
                if (!inputs[i].Item1 || string.IsNullOrWhiteSpace(inputs[i].Item2)) { _configs[i].Enabled = false; continue; }
                _configs[i].CobId = Convert.ToUInt32(inputs[i].Item2.Trim(), 16);
                _configs[i].StartByte = int.Parse(inputs[i].Item3.Trim());
                _configs[i].EndByte = int.Parse(inputs[i].Item4.Trim());
                if (_configs[i].StartByte < 0 || _configs[i].EndByte > 7 || _configs[i].StartByte > _configs[i].EndByte)
                { StatusText = $"通道{i + 1}字节范围错误"; return; }
                _configs[i].Enabled = true;
            }
            for (int i = 0; i < 4; i++) _lastSampleTimes[i] = DateTime.MinValue;
            ((LinearAxis)PlotModel.Axes[1]).Reset();
            ((LinearAxis)PlotModel.Axes[2]).Reset();
            _canBus.FrameReceived += OnFrameReceived;
            IsRunning = true;
            StatusText = "监控中";
        }
        catch { StatusText = "参数格式错误"; }
    }

    [RelayCommand]
    private void Stop()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        IsRunning = false;
        StatusText = "已停止";
    }

    [RelayCommand]
    private void Clear()
    {
        foreach (var s in _series) s.Points.Clear();
        _sampleCount = 0;
        PlotModel.InvalidatePlot(true);
        StatusText = IsRunning ? "监控中" : "已清空";
    }

    [RelayCommand]
    private void AutoFit()
    {
        double minLeft = double.MaxValue, maxLeft = double.MinValue;
        double minRight = double.MaxValue, maxRight = double.MinValue;
        int minX = int.MaxValue, maxX = int.MinValue;

        for (int i = 0; i < 2; i++)
            if (_series[i].Points.Count > 0)
                foreach (var p in _series[i].Points)
                {
                    minLeft = Math.Min(minLeft, p.Y);
                    maxLeft = Math.Max(maxLeft, p.Y);
                    minX = Math.Min(minX, (int)p.X);
                    maxX = Math.Max(maxX, (int)p.X);
                }

        for (int i = 2; i < 4; i++)
            if (_series[i].Points.Count > 0)
                foreach (var p in _series[i].Points)
                {
                    minRight = Math.Min(minRight, p.Y);
                    maxRight = Math.Max(maxRight, p.Y);
                    minX = Math.Min(minX, (int)p.X);
                    maxX = Math.Max(maxX, (int)p.X);
                }

        if (minLeft != double.MaxValue)
        {
            var range = maxLeft - minLeft;
            var margin = range > 0 ? range * 0.1 : Math.Abs(minLeft) * 0.1 + 1;
            ((LinearAxis)PlotModel.Axes[1]).Minimum = minLeft - margin;
            ((LinearAxis)PlotModel.Axes[1]).Maximum = maxLeft + margin;
        }
        if (minRight != double.MaxValue)
        {
            var range = maxRight - minRight;
            var margin = range > 0 ? range * 0.1 : Math.Abs(minRight) * 0.1 + 1;
            ((LinearAxis)PlotModel.Axes[2]).Minimum = minRight - margin;
            ((LinearAxis)PlotModel.Axes[2]).Maximum = maxRight + margin;
        }
        if (minX != int.MaxValue)
        {
            ((LinearAxis)PlotModel.Axes[0]).Minimum = minX;
            ((LinearAxis)PlotModel.Axes[0]).Maximum = maxX;
        }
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
            if (frame.Data.Length < _configs[ch].EndByte + 1) continue;
            long value = 0;
            for (int i = 0; i < len; i++)
                value |= (long)frame.Data[_configs[ch].StartByte + i] << (i * 8);
            if (len <= 2) value = (short)value;
            else if (len == 3) value = (value & 0x800000) != 0 ? value | unchecked((long)0xFFFFFFFFFF000000) : value;
            else if (len == 4) value = (int)value;

            App.Current.Dispatcher.Invoke(() =>
            {
                _series[ch].Points.Add(new DataPoint(_sampleCount, value));
                if (_series[ch].Points.Count > 500) _series[ch].Points.RemoveAt(0);
                _sampleCount++;
                if (AutoScroll && PlotModel.Axes[0] is LinearAxis xAxis)
                {
                    xAxis.Minimum = Math.Max(0, _sampleCount - 500);
                    xAxis.Maximum = _sampleCount;
                }
                PlotModel.InvalidatePlot(true);
            });
        }
    }

    public void Dispose()
    {
        if (IsRunning) _canBus.FrameReceived -= OnFrameReceived;
    }
}
