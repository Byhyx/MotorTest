using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Wpf.ViewModels;

public partial class RawFrameMonitorViewModel : ObservableObject, IDisposable
{
    private const int MaxDisplayCount = 2000;
    private const int CsvFlushLineThreshold = 200;
    private static readonly TimeSpan CsvFlushInterval = TimeSpan.FromMilliseconds(500);

    private readonly ICanBus _canBus;
    private readonly ISettingsService _settings;
    private readonly ICanTrafficGate? _trafficGate;
    private readonly Queue<FrameItem> _pendingFrames = new();
    private readonly object _pendingLock = new();
    private readonly object _csvLock = new();
    private readonly List<string> _csvPendingLines = new(CsvFlushLineThreshold);

    [ObservableProperty] private long _rxCount;
    [ObservableProperty] private long _txCount;
    [ObservableProperty] private long _txErrorCount;
    [ObservableProperty] private long _rxDrop;
    [ObservableProperty] private double _busLoad;

    private long _lastRxCount;
    private long _lastTxCount;
    private DateTime _lastCalcTime = DateTime.Now;
    [ObservableProperty] private string _sendId = "601";
    [ObservableProperty] private string _sendData = "40 60 60 00 00 00 00 00";
    [ObservableProperty] private bool _isCapturing = false;
    [ObservableProperty] private bool _isSavingToFile = false;
    [ObservableProperty] private string _saveFilePath = "";
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private bool _filterEnabled = false;
    [ObservableProperty] private string _filterIdStart = "000";
    [ObservableProperty] private string _filterIdEnd = "7FF";

    public ObservableCollection<FilterRangeItem> FilterRanges { get; } = new();

    private StreamWriter? _csvWriter;
    private DateTime _lastCsvFlushUtc = DateTime.UtcNow;

    public ObservableCollection<FrameItem> Frames { get; } = new();

    public event Action? SaveFileDialogRequested;
    public event Action? FilterConfigRequested;
    public event Action? FrameTrendRequested;
    public event Action? BatchSendRequested;

    public RawFrameMonitorViewModel(ICanBus canBus, ISettingsService settings, ICanTrafficGate? trafficGate = null)
    {
        _canBus = canBus;
        _settings = settings;
        _trafficGate = trafficGate;
        _canBus.FrameReceived += OnFrameReceived;
        _canBus.FrameSent += OnFrameSent;
    }

    private void OnFrameReceived(CanFrame frame)
    {
        if (!IsCapturing) return;
        if (FilterEnabled && !IsFrameInRange(frame.Id)) return;
        var item = new FrameItem(DateTime.Now, "RX", frame.Id, frame.ToArray());
        lock (_pendingLock)
            _pendingFrames.Enqueue(item);
        if (IsSavingToFile && _csvWriter != null)
            WriteToCsv(item);
    }

    private void OnFrameSent(CanFrame frame)
    {
        if (!IsCapturing) return;
        if (FilterEnabled && !IsFrameInRange(frame.Id)) return;
        var item = new FrameItem(DateTime.Now, "TX", frame.Id, frame.ToArray());
        lock (_pendingLock)
            _pendingFrames.Enqueue(item);
        if (IsSavingToFile && _csvWriter != null)
            WriteToCsv(item);
    }

    private bool IsFrameInRange(uint id)
    {
        if (FilterRanges.Count == 0)
        {
            try
            {
                uint start = Convert.ToUInt32(FilterIdStart.Trim(), 16);
                uint end = Convert.ToUInt32(FilterIdEnd.Trim(), 16);
                return id >= start && id <= end;
            }
            catch { return true; }
        }
        return FilterRanges.Any(r => r.IsInRange(id));
    }

    /// <summary>
    /// 由 View 的 DispatcherTimer 在 UI 线程定时调用，将缓冲帧刷新到 Frames 集合。
    /// </summary>
    public void Flush()
    {
        List<FrameItem> batch;
        lock (_pendingLock)
        {
            if (_pendingFrames.Count == 0) goto UpdateStats;
            batch = new List<FrameItem>(_pendingFrames);
            _pendingFrames.Clear();
        }

        foreach (var item in batch)
        {
            if (Frames.Count >= MaxDisplayCount)
                Frames.RemoveAt(0);
            Frames.Add(item);
        }

        UpdateStats:
        var stats = _canBus.GetStats();
        RxCount      = stats.RxCount;
        TxCount      = stats.TxCount;
        TxErrorCount = stats.TxErrorCount;
        RxDrop       = stats.RxDropCount;

        var now = DateTime.Now;
        var elapsed = (now - _lastCalcTime).TotalSeconds;
        if (elapsed >= 1.0)
        {
            long totalFrames = (stats.RxCount - _lastRxCount) + (stats.TxCount - _lastTxCount);
            long totalBits = totalFrames * 130; // 每帧约130位（1起始+11标识符+1RTR+6控制+64数据+15CRC+2ACK+7结束+帧间隔）
            int baudRate = _settings.Current.Connection.BaudRate switch
            {
                "Baud125K" => 125000,
                "Baud250K" => 250000,
                "Baud500K" => 500000,
                "Baud1000K" => 1000000,
                _ => 500000
            };
            BusLoad = (totalBits / elapsed / baudRate) * 100.0;
            _lastRxCount = stats.RxCount;
            _lastTxCount = stats.TxCount;
            _lastCalcTime = now;
        }

        lock (_csvLock)
            TryFlushCsvBufferNoThrow(force: false);
    }

    [RelayCommand]
    private void SendFrame()
    {
        if (_trafficGate?.IsPaused == true)
            return;

        try
        {
            uint id = Convert.ToUInt32(SendId.Trim(), 16);
            var parts = SendData.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var data = parts.Select(p => Convert.ToByte(p, 16)).ToArray();
            _canBus.Send(new CanFrame(id, data));
        }
        catch { /* 格式错误忽略 */ }
    }

    [RelayCommand]
    private void StartCapture() => IsCapturing = true;

    [RelayCommand]
    private void StopCapture()
    {
        IsCapturing = false;
        lock (_pendingLock) _pendingFrames.Clear();
    }

    [RelayCommand]
    private void ClearFrames()
    {
        Frames.Clear();
        lock (_pendingLock) _pendingFrames.Clear();
    }

    [RelayCommand]
    private void OpenFilterConfig() => FilterConfigRequested?.Invoke();

    [RelayCommand]
    private void OpenFrameTrend() => FrameTrendRequested?.Invoke();

    [RelayCommand]
    private void OpenBatchSend() => BatchSendRequested?.Invoke();

    public void SetSaveFilePath(string? path)
    {
        SaveFilePath = path ?? "";
        CloseCsvWriter();
        if (string.IsNullOrEmpty(path))
        {
            IsSavingToFile = false;
        }
        else if (IsSavingToFile)
        {
            OpenCsvWriter();
        }
    }

    partial void OnIsSavingToFileChanged(bool value)
    {
        if (value)
        {
            SaveFileDialogRequested?.Invoke();
        }
        else
        {
            CloseCsvWriter();
        }
    }

    private void OpenCsvWriter()
    {
        try
        {
            _csvWriter = new StreamWriter(SaveFilePath, append: true, System.Text.Encoding.UTF8);
            _lastCsvFlushUtc = DateTime.UtcNow;
            if (new FileInfo(SaveFilePath).Length == 0)
                _csvWriter.WriteLine("时间戳,方向,帧ID,数据");
        }
        catch { _csvWriter = null; }
    }

    private void CloseCsvWriter()
    {
        lock (_csvLock)
        {
            TryFlushCsvBufferNoThrow(force: true);
            _csvWriter?.Dispose();
            _csvWriter = null;
            _csvPendingLines.Clear();
        }
    }

    private void WriteToCsv(FrameItem item)
    {
        try
        {
            lock (_csvLock)
            {
                if (_csvWriter is null) return;

                _csvPendingLines.Add($"{item.TimestampStr},{item.Direction},{item.IdStr},{item.DataStr}");
                TryFlushCsvBufferNoThrow(force: false);
            }
        }
        catch { /* 忽略写入错误 */ }
    }

    private void TryFlushCsvBufferNoThrow(bool force)
    {
        if (_csvWriter is null || _csvPendingLines.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var shouldFlush = force
            || _csvPendingLines.Count >= CsvFlushLineThreshold
            || (now - _lastCsvFlushUtc) >= CsvFlushInterval;

        if (!shouldFlush) return;

        foreach (var line in _csvPendingLines)
            _csvWriter.WriteLine(line);

        _csvPendingLines.Clear();
        _csvWriter.Flush();
        _lastCsvFlushUtc = now;
    }

    public void Dispose()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        _canBus.FrameSent -= OnFrameSent;
        CloseCsvWriter();
    }
}

public record FrameItem(DateTime Timestamp, string Direction, uint Id, byte[] Data)
{
    public string TimestampStr => Timestamp.ToString("HH:mm:ss.fff");
    public string IdStr        => $"0x{Id:X3}";
    public string DataStr      => Data == null ? "" : string.Join(" ", Data.Select(b => b.ToString("X2")));
}
