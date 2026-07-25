using System.Collections.ObjectModel;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Mileage;
using MotorTester.Core.Settings;
using MotorTester.Core.Trend;

namespace MotorTester.Wpf.ViewModels;

public partial class TrendChannelItem : ObservableObject
{
    public TrendChannel Channel { get; }
    public string DisplayName { get; }
    public string Unit { get; }
    public bool RightAxis { get; }
    public string AxisLabel { get; }

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private string _statText = "";

    public TrendChannelItem(TrendChannel ch)
    {
        Channel = ch;
        var meta = TrendChannelMeta.All[ch];
        DisplayName = meta.DisplayName;
        Unit = meta.Unit;
        RightAxis = meta.RightAxis;
        AxisLabel = meta.RightAxis ? " Right->" : " <-Left";
        _isVisible = meta.DefaultVisible;
    }
}

public partial class TrendChartViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly MileageRepository _mileageRepo;

    private IMotorController? _motor;
    private TrendSampler? _sampler;
    private MileageCalculator? _mileage;

    private CancellationTokenSource _chartTimerCts = new();
    private Task _chartTimerTask = Task.CompletedTask;
    private bool _chartTimerRunning;

    private readonly int _chartRefreshIntervalMs;

    private long _scheduledRefreshCount;
    private long _renderedRefreshCount;
    private long _reportedScheduledBase;
    private long _reportedRenderedBase;
    private long _extraDropCount;
    private DateTime _lastPerfReportUtc = DateTime.UtcNow;
    private double _renderCostSumMs;
    private int _renderCostSamples;

    [ObservableProperty] private string _nodeIdInput = "1";
    [ObservableProperty] private string _activeNodeId = "Not connected";
    [ObservableProperty] private int _sampleIntervalMs;
    [ObservableProperty] private string _mileageText = "0.000000 km";
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private bool _isUiActive;
    [ObservableProperty] private bool _suppressSdoMonitorDuringRecording;
    [ObservableProperty] private bool _cursorRulerEnabled;
    [ObservableProperty] private string _cursorRulerText = "";
    [ObservableProperty] private string _renderPerfText = "FPS 0.0 | Render 0.0ms | Drop 0";
    [ObservableProperty] private bool _smoothDisplay = true;

    public int ChartMaxPoints { get; }
    public int ChartStatIntervalMs { get; }
    public int ChartAutoFitIntervalMs { get; }
    public double ChartPointDensity { get; }

    public ObservableCollection<TrendChannelItem> Channels { get; } =
        new(Enum.GetValues<TrendChannel>().Select(ch => new TrendChannelItem(ch)));

    public event Action? ChartRefreshRequested;
    public event Action<bool>? SuppressSdoMonitorOptionChanged;
    public event Action<bool>? CursorRulerEnabledChanged;
    public event Action<string>? MileageTextChanged;

    public TrendDataBuffer? Buffer => _sampler?.Buffer;

    public TrendChartViewModel(
        IMotorControllerFactory factory,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        MileageRepository mileageRepo)
    {
        _factory = factory;
        _settings = settings;
        _dispatcher = dispatcher;
        _mileageRepo = mileageRepo;

        var ui = settings.Current.Ui;
        _sampleIntervalMs = ui.ChartSampleIntervalMs;
        _chartRefreshIntervalMs = Math.Clamp(ui.ChartRefreshIntervalMs, 16, 1000);
        ChartStatIntervalMs = Math.Clamp(ui.ChartStatIntervalMs, 100, 2000);
        ChartAutoFitIntervalMs = Math.Clamp(ui.ChartAutoFitIntervalMs, 100, 2000);
        ChartMaxPoints = Math.Clamp(ui.ChartMaxPoints, 300, 5000);
        ChartPointDensity = double.IsFinite(ui.ChartPointDensity) ? Math.Clamp(ui.ChartPointDensity, 0.5, 3.0) : 1.3;
        _smoothDisplay = ui.ChartSmoothDisplay;

        var saved = mileageRepo.Load();
        if (saved.TryGetValue(1, out var km))
        {
            _mileage = new MileageCalculator(settings.Current.Mileage);
            _mileage.SetTotal(km);
            _mileageText = $"{km:F6} km";
        }
    }

    partial void OnSampleIntervalMsChanged(int value)
    {
        if (_sampler is not null) _sampler.IntervalMs = value;
        _settings.Current.Ui.ChartSampleIntervalMs = value;
        _ = _settings.SaveAsync();
    }

    partial void OnIsRecordingChanged(bool value)
    {
        StartRecordingCommand.NotifyCanExecuteChanged();
        StopRecordingCommand.NotifyCanExecuteChanged();
        UpdateChartTimerState();
    }

    partial void OnSuppressSdoMonitorDuringRecordingChanged(bool value)
    {
        SuppressSdoMonitorOptionChanged?.Invoke(value);
    }

    partial void OnCursorRulerEnabledChanged(bool value)
    {
        CursorRulerEnabledChanged?.Invoke(value);
        if (!value) CursorRulerText = "";
    }

    partial void OnSmoothDisplayChanged(bool value)
    {
        _settings.Current.Ui.ChartSmoothDisplay = value;
        _ = _settings.SaveAsync();
        ChartRefreshRequested?.Invoke();
    }

    public void SetUiActive(bool isActive)
    {
        if (IsUiActive == isActive) return;
        IsUiActive = isActive;
        UpdateChartTimerState();
    }

    [RelayCommand]
    private void ApplyNodeId()
    {
        string input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out var id1) && SetNode(id1)
            : byte.TryParse(input, out var id2) && SetNode(id2);
        if (!ok) ActiveNodeId = "Invalid node id";
    }

    public void SetNodeId(byte nodeId)
    {
        NodeIdInput = nodeId.ToString();
        SetNode(nodeId);
    }

    private bool SetNode(byte nodeId)
    {
        if (nodeId == 0) return false;

        SaveMileage();

        _sampler?.Dispose();
        _sampler = null;
        if (_motor is not null)
        {
            _motor.DataUpdated -= OnDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }

        _motor = _factory.Create(nodeId);
        _sampler = new TrendSampler(_motor, SampleIntervalMs);
        _mileage = new MileageCalculator(_settings.Current.Mileage);
        IsRecording = false;
        StartRecordingCommand.NotifyCanExecuteChanged();
        StopRecordingCommand.NotifyCanExecuteChanged();

        var saved = _mileageRepo.Load();
        if (saved.TryGetValue(nodeId, out var km)) _mileage.SetTotal(km);

        MileageText = $"{_mileage.TotalKm:F6} km";
        MileageTextChanged?.Invoke(MileageText);

        _motor.DataUpdated += OnDataUpdated;
        ActiveNodeId = $"Node 0x{nodeId:X2}";

        UpdateChartTimerState();

        return true;
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        if (_mileage is null) return;
        double deltaKm = _mileage.Feed(data.AbsolutePosition);
        if (deltaKm <= 0) return;

        var text = $"{_mileage.TotalKm:F6} km";
        _dispatcher.Invoke(() =>
        {
            MileageText = text;
            MileageTextChanged?.Invoke(text);
        });
    }

    private void UpdateChartTimerState()
    {
        if (IsUiActive && IsRecording) StartChartTimer();
        else StopChartTimer();
    }

    private void StartChartTimer()
    {
        if (_chartTimerRunning || _sampler is null) return;
        _chartTimerRunning = true;
        _chartTimerCts = new CancellationTokenSource();
        _chartTimerTask = RunChartTimerAsync(_chartTimerCts.Token);
    }

    private void StopChartTimer()
    {
        if (!_chartTimerRunning) return;
        _chartTimerCts.Cancel();
        _chartTimerRunning = false;
    }

    private async Task RunChartTimerAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_chartRefreshIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsUiActive) continue;
                Interlocked.Increment(ref _scheduledRefreshCount);

                await _dispatcher.InvokeAsync(() =>
                {
                    ChartRefreshRequested?.Invoke();
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _chartTimerRunning = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartRecording))]
    private void StartRecording()
    {
        if (_sampler is null) return;
        _sampler.StartRecording();
        IsRecording = true;
    }

    private bool CanStartRecording() => _sampler is not null && !IsRecording;

    [RelayCommand(CanExecute = nameof(CanStopRecording))]
    private void StopRecording()
    {
        _sampler?.StopRecording();
        IsRecording = false;
    }

    private bool CanStopRecording() => IsRecording;

    [RelayCommand]
    private void ResetMileage()
    {
        _mileage?.Reset();
        MileageText = "0.000000 km";
        MileageTextChanged?.Invoke(MileageText);
    }

    [RelayCommand]
    private void ClearBuffer()
    {
        _sampler?.Buffer.Clear();
        ChartRefreshRequested?.Invoke();
    }

    public void ReportRenderResult(double renderMs, int visibleChannels, int renderedPoints, bool droppedFrame = false)
    {
        if (droppedFrame)
        {
            Interlocked.Increment(ref _extraDropCount);
        }
        else
        {
            Interlocked.Increment(ref _renderedRefreshCount);
            if (double.IsFinite(renderMs) && renderMs >= 0)
            {
                _renderCostSumMs += renderMs;
                _renderCostSamples++;
            }
        }

        var now = DateTime.UtcNow;
        double elapsedS = (now - _lastPerfReportUtc).TotalSeconds;
        if (elapsedS < 1.0) return;

        long scheduled = Interlocked.Read(ref _scheduledRefreshCount);
        long rendered = Interlocked.Read(ref _renderedRefreshCount);
        long extraDrop = Interlocked.Exchange(ref _extraDropCount, 0);

        long deltaScheduled = scheduled - _reportedScheduledBase;
        long deltaRendered = rendered - _reportedRenderedBase;
        long dropped = Math.Max(0, deltaScheduled - deltaRendered) + extraDrop;

        double fps = deltaRendered / Math.Max(elapsedS, 0.001);
        double avgRenderMs = _renderCostSamples > 0 ? _renderCostSumMs / _renderCostSamples : 0;

        RenderPerfText = $"FPS {fps:F1} | Render {avgRenderMs:F1}ms | Drop {dropped} | Ch {visibleChannels} | Pts {renderedPoints}";

        _reportedScheduledBase = scheduled;
        _reportedRenderedBase = rendered;
        _lastPerfReportUtc = now;
        _renderCostSumMs = 0;
        _renderCostSamples = 0;
    }

    public void SaveMileage()
    {
        if (_mileage is null) return;
        if (!byte.TryParse(NodeIdInput.Trim(), out byte id)) return;
        var all = _mileageRepo.Load();
        all[id] = _mileage.TotalKm;
        _mileageRepo.Save(all);
    }

    public void ResetMileageValue()
    {
        ResetMileage();
    }

    public void Dispose()
    {
        StopChartTimer();
        SaveMileage();
        _sampler?.Dispose();
        _sampler = null;
        if (_motor is not null)
        {
            _motor.DataUpdated -= OnDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }
    }
}
