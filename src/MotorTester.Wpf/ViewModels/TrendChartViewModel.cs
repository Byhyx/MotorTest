using System.Collections.ObjectModel;
using System.ComponentModel;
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
    [ObservableProperty] private string _recordStatusText = "";

    // ── 记录会话：一次往复一条记录，多次记录叠加对比（仅会话内存）─────
    public const int MaxRecordCount = 10;
    public const int MaxComparisonCount = 4;

    private TrendRecordCapture? _activeCapture;
    private bool _activeCaptureIsAuto;
    private DateTime _activeCaptureStartLocal;
    private Dictionary<string, string> _activeParameterSnapshot = new();
    private int _autoRecordSeq;
    private int _manualRecordSeq;
    private int _lineStyleCounter;

    /// <summary>本次会话已保存的记录（最多 10 条，最旧的未勾选记录会被淘汰）</summary>
    public ObservableCollection<TrendRecordItem> Records { get; } = [];

    /// <summary>
    /// 活动记录的首条采样时间（与保存后的 TrendRecord.StartTime 同源），
    /// 供对比模式 live 段按相对秒对齐；无活动记录或尚无采样时为 null。
    /// </summary>
    public DateTime? ActiveRecordStartTime => _activeCapture?.FirstSampleTime;

    /// <summary>记录增删或对比勾选变化（供 View 重绘叠加曲线）</summary>
    public event Action? RecordsChanged;

    /// <summary>是否存在勾选用于对比的记录</summary>
    public bool HasComparisonSelection => SelectedRecordCount > 0;

    internal int SelectedRecordCount => Records.Count(r => r.IsSelected);

    /// <summary>快捷参数（按 appsettings.yaml Ui.QuickParameterAddresses 映射，跳过不存在的地址）</summary>
    public IReadOnlyList<ParameterItem> QuickParams { get; }

    /// <summary>时间轴显示窗口下拉项（索引与 DisplayWindowSecondsTable 对应）</summary>
    public IReadOnlyList<string> DisplayWindowOptions { get; } =
        ["全部", "最近 5s", "最近 10s", "最近 30s", "最近 60s", "最近 5min"];

    private static readonly int[] DisplayWindowSecondsTable = [0, 5, 10, 30, 60, 300];

    [ObservableProperty] private int _displayWindowIndex;

    public int DisplayWindowSeconds =>
        DisplayWindowSecondsTable[Math.Clamp(DisplayWindowIndex, 0, DisplayWindowSecondsTable.Length - 1)];

    partial void OnDisplayWindowIndexChanged(int value)
    {
        _settings.Current.Ui.ChartDisplayWindowSeconds = DisplayWindowSeconds;
        _ = _settings.SaveAsync();
        ChartRefreshRequested?.Invoke();
    }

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
    public MotorControlViewModel? MotorControl { get; }
    public ParameterViewModel? Parameter { get; }

    public TrendChartViewModel(
        IMotorControllerFactory factory,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        MileageRepository mileageRepo,
        MotorControlViewModel? motorControl = null,
        ParameterViewModel? parameter = null)
    {
        _factory = factory;
        _settings = settings;
        _dispatcher = dispatcher;
        _mileageRepo = mileageRepo;
        MotorControl = motorControl;
        Parameter = parameter;

        var ui = settings.Current.Ui;
        _sampleIntervalMs = ui.ChartSampleIntervalMs;
        _chartRefreshIntervalMs = Math.Clamp(ui.ChartRefreshIntervalMs, 16, 1000);
        ChartStatIntervalMs = Math.Clamp(ui.ChartStatIntervalMs, 100, 2000);
        ChartAutoFitIntervalMs = Math.Clamp(ui.ChartAutoFitIntervalMs, 100, 2000);
        ChartMaxPoints = Math.Clamp(ui.ChartMaxPoints, 300, 5000);
        ChartPointDensity = double.IsFinite(ui.ChartPointDensity) ? Math.Clamp(ui.ChartPointDensity, 0.5, 3.0) : 1.3;
        _smoothDisplay = ui.ChartSmoothDisplay;
        int savedWindowIndex = Array.IndexOf(DisplayWindowSecondsTable, Math.Clamp(ui.ChartDisplayWindowSeconds, 0, 300));
        _displayWindowIndex = savedWindowIndex >= 0 ? savedWindowIndex : 0;

        var saved = mileageRepo.Load();
        if (saved.TryGetValue(1, out var km))
        {
            _mileage = new MileageCalculator(settings.Current.Mileage);
            _mileage.SetTotal(km);
            _mileageText = $"{km:F6} km";
        }

        // 快捷参数映射（Parameter.Items 在构造期已同步填充，按地址忽略大小写匹配）
        QuickParams = BuildQuickParams(parameter, ui.QuickParameterAddresses);

        // 往复联动：往复运行时自动开始记录，停止时自动保存
        if (MotorControl is not null)
            MotorControl.PropertyChanged += OnMotorControlPropertyChanged;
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

        // 节点切换：未完成的记录直接丢弃
        DiscardActiveCapture();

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

    // ── 记录会话：手动命令与往复自动联动共用 ────────────────

    [RelayCommand(CanExecute = nameof(CanStartRecording))]
    private void StartRecording() => StartRecordingCore(isAuto: false);

    private bool CanStartRecording() => _sampler is not null && !IsRecording;

    /// <summary>
    /// 开始记录：手动命令与往复自动联动共用。
    /// isAuto=true 表示由往复联动自动触发，往复停止时会自动保存。
    /// </summary>
    private void StartRecordingCore(bool isAuto)
    {
        if (_sampler is null || IsRecording) return;

        _activeCaptureStartLocal = DateTime.Now;
        _activeCapture = _sampler.StartRecording();
        _activeCaptureIsAuto = isAuto;
        _activeParameterSnapshot = new Dictionary<string, string>();
        _activeCapture.CapacityReached += OnActiveCaptureCapacityReached;
        IsRecording = true;

        // 参数快照异步读取，不阻塞记录开始
        _ = CaptureParameterSnapshotAsync(_activeCapture, _activeParameterSnapshot);

        RecordStatusText = isAuto ? "往复联动开始，自动记录中..." : "正在记录...";
    }

    [RelayCommand(CanExecute = nameof(CanStopRecording))]
    private void StopRecording() => StopRecordingCore();

    private bool CanStopRecording() => IsRecording;

    /// <summary>停止记录并冻结为 TrendRecord（自动/手动共用）</summary>
    private void StopRecordingCore()
    {
        if (!IsRecording) return;
        _sampler?.StopRecording();

        var capture = _activeCapture;
        bool isAuto = _activeCaptureIsAuto;
        _activeCapture = null;
        _activeCaptureIsAuto = false;
        IsRecording = false;

        if (capture is null) return;

        capture.CapacityReached -= OnActiveCaptureCapacityReached;
        var record = capture.Complete(BuildRecordName(isAuto), isAuto, BuildRecordMetadata(), _activeParameterSnapshot);
        AddRecord(record);
    }

    /// <summary>丢弃未完成的记录（节点切换/释放时调用）</summary>
    private void DiscardActiveCapture()
    {
        if (_activeCapture is not null)
            _activeCapture.CapacityReached -= OnActiveCaptureCapacityReached;
        _activeCapture = null;
        _activeCaptureIsAuto = false;
        _activeParameterSnapshot = new Dictionary<string, string>();
        IsRecording = false;
    }

    /// <summary>记录名称：自动 "往复 #{n} mm:ss"，手动 "采集 #{n} mm:ss"（开始时刻）</summary>
    private string BuildRecordName(bool isAuto)
    {
        string timeText = _activeCaptureStartLocal.ToString("mm:ss");
        return isAuto
            ? $"往复 #{++_autoRecordSeq} {timeText}"
            : $"采集 #{++_manualRecordSeq} {timeText}";
    }

    /// <summary>元数据：节点/采样周期 + 往复输入参数</summary>
    private Dictionary<string, string> BuildRecordMetadata()
    {
        var metadata = new Dictionary<string, string>
        {
            ["节点"] = ActiveNodeId,
            ["采样周期"] = $"{SampleIntervalMs}ms",
        };

        if (MotorControl is not null)
        {
            metadata["位置A"] = MotorControl.PositionA;
            metadata["位置B"] = MotorControl.PositionB;
            metadata["到位误差"] = MotorControl.PositionWindow;
            metadata["速度"] = MotorControl.CycleProfileVelocity;
            metadata["加速"] = MotorControl.CycleAccelMs;
            metadata["减速"] = MotorControl.CycleDecelMs;
            metadata["停留"] = MotorControl.CycleDwellMs;
            metadata["循环"] = MotorControl.LoopCount;
        }

        return metadata;
    }

    /// <summary>异步读取快捷参数作为记录快照；读取失败/未读取的值原样保留</summary>
    private async Task CaptureParameterSnapshotAsync(TrendRecordCapture capture, Dictionary<string, string> snapshot)
    {
        if (Parameter is null) return;

        var addresses = _settings.Current.Ui.QuickParameterAddresses;
        if (addresses is null) return;

        foreach (var address in addresses)
        {
            // 记录已被停止/丢弃时不再继续读取
            if (!ReferenceEquals(_activeCapture, capture)) return;

            var item = FindParameterItem(Parameter, address);
            if (item is null) continue;

            try
            {
                await Parameter.ReadItemAsync(item);
            }
            catch
            {
                // 读取异常时保留原值（"-"/"读取失败" 原样记录）
            }

            snapshot[$"{item.Address} {item.Name}"] = item.CurrentValue;
        }
    }

    private void OnActiveCaptureCapacityReached()
    {
        // 容量事件来自采样后台线程，必须回到 UI 线程更新状态
        _dispatcher.Invoke(() =>
        {
            if (!IsRecording) return;
            RecordStatusText = "记录点数达到容量上限，后续采样已丢弃（记录将标记为已截断）";
        });
    }

    /// <summary>加入记录：达到 10 条时删除最旧的未勾选记录，全部勾选则拒绝</summary>
    private void AddRecord(TrendRecord record)
    {
        if (Records.Count >= MaxRecordCount)
        {
            var oldestUnselected = Records.FirstOrDefault(r => !r.IsSelected);
            if (oldestUnselected is null)
            {
                RecordStatusText = $"记录已达上限 {MaxRecordCount} 条且均在对比中，新记录已丢弃";
                return;
            }
            Records.Remove(oldestUnselected);
        }

        var item = new TrendRecordItem(record, _lineStyleCounter++, this);
        Records.Add(item);
        RecordStatusText = $"已保存记录 {item.Name}（{item.SampleCountText}，时长 {item.DurationText}）"
            + (record.Truncated ? "，已截断" : "");
        NotifyRecordsChanged();
    }

    internal void DeleteRecord(TrendRecordItem item)
    {
        if (!Records.Remove(item)) return;
        RecordStatusText = $"已删除记录 {item.Name}";
        NotifyRecordsChanged();
    }

    internal void NotifyRecordsChanged()
    {
        OnPropertyChanged(nameof(HasComparisonSelection));
        RecordsChanged?.Invoke();
    }

    private static IReadOnlyList<ParameterItem> BuildQuickParams(
        ParameterViewModel? parameter, IReadOnlyList<string>? addresses)
    {
        if (parameter is null || addresses is null) return Array.Empty<ParameterItem>();

        var result = new List<ParameterItem>();
        var seen = new HashSet<ParameterItem>();
        foreach (var address in addresses)
        {
            var item = FindParameterItem(parameter, address);
            if (item is not null && seen.Add(item))
                result.Add(item);
        }
        return result;
    }

    private static ParameterItem? FindParameterItem(ParameterViewModel parameter, string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var target = address.Trim();
        return parameter.Items.FirstOrDefault(
            i => string.Equals(i.Address, target, StringComparison.OrdinalIgnoreCase));
    }

    // ── 往复联动 ────────────────────────────────────────────

    private void OnMotorControlPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MotorControlViewModel.IsCycleRunning)) return;
        _dispatcher.Invoke(SyncRecordingWithCycleState);
    }

    /// <summary>
    /// 联动规则：往复启动且当前未记录 → 自动开始（isAuto）；
    /// 往复停止且活动记录为自动记录 → 自动保存。
    /// 手动记录期间往复启停不新建、不结束记录。
    /// </summary>
    private void SyncRecordingWithCycleState()
    {
        if (MotorControl is null) return;

        if (MotorControl.IsCycleRunning)
        {
            if (!IsRecording && _sampler is not null)
                StartRecordingCore(isAuto: true);
        }
        else if (IsRecording && _activeCaptureIsAuto)
        {
            StopRecordingCore();
        }
    }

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
        if (MotorControl is not null)
            MotorControl.PropertyChanged -= OnMotorControlPropertyChanged;
        DiscardActiveCapture();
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
