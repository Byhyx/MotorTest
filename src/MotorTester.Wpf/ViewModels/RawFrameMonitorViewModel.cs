using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.ViewModels;

public partial class RawFrameMonitorViewModel : ObservableObject
{
    private const int MaxDisplayCount = 2000;

    private readonly ICanBus _canBus;
    private readonly Queue<FrameItem> _pendingFrames = new();
    private readonly object _pendingLock = new();

    [ObservableProperty] private long _rxCount;
    [ObservableProperty] private long _txCount;
    [ObservableProperty] private long _txErrorCount;
    [ObservableProperty] private long _rxDrop;
    [ObservableProperty] private string _sendId = "601";
    [ObservableProperty] private string _sendData = "40 60 60 00 00 00 00 00";
    [ObservableProperty] private bool _isCapturing = false;

    public ObservableCollection<FrameItem> Frames { get; } = new();

    public RawFrameMonitorViewModel(ICanBus canBus)
    {
        _canBus = canBus;
        _canBus.FrameReceived += OnFrameReceived;
    }

    private void OnFrameReceived(CanFrame frame)
    {
        if (!IsCapturing) return;
        lock (_pendingLock)
            _pendingFrames.Enqueue(new FrameItem(DateTime.Now, "RX", frame.Id, frame.Data));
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
    }

    [RelayCommand]
    private void SendFrame()
    {
        try
        {
            uint id = Convert.ToUInt32(SendId.Trim(), 16);
            var parts = SendData.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var data = parts.Select(p => Convert.ToByte(p, 16)).ToArray();
            _canBus.Send(new CanFrame(id, data));

            var item = new FrameItem(DateTime.Now, "TX", id, data);
            if (Frames.Count >= MaxDisplayCount) Frames.RemoveAt(0);
            Frames.Add(item);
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
}

public record FrameItem(DateTime Timestamp, string Direction, uint Id, byte[] Data)
{
    public string TimestampStr => Timestamp.ToString("HH:mm:ss.fff");
    public string IdStr        => $"0x{Id:X3}";
    public string DataStr      => Data == null ? "" : string.Join(" ", Data.Select(b => b.ToString("X2")));
}
