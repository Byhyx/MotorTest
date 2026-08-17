using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf.ViewModels;

public record ModbusFrameItem(DateTime Timestamp, string Direction, byte SlaveId, byte[] Data)
{
    public string TimestampStr => Timestamp.ToString("HH:mm:ss.fff");
    public string SlaveIdStr => $"0x{SlaveId:X2}";
    public string DataStr => Data is null ? "" : string.Join(" ", Data.Select(b => b.ToString("X2")));
}

public partial class ModbusFrameMonitorViewModel : ObservableObject, IDisposable
{
    private const int MaxDisplayCount = 2000;
    private readonly IModbusClient _modbus;
    private readonly object _pendingLock = new();
    private readonly Queue<ModbusFrameItem> _pendingFrames = new();

    public ObservableCollection<ModbusFrameItem> Frames { get; } = [];

    [ObservableProperty] private bool _isCapturing;
    [ObservableProperty] private bool _filterEnabled;
    [ObservableProperty] private byte _filterSlaveId = 1;
    [ObservableProperty] private bool _autoScroll = true;

    public ModbusFrameMonitorViewModel(IModbusClient modbus)
    {
        _modbus = modbus;
    }

    [RelayCommand]
    private void StartCapture()
    {
        if (IsCapturing) return;
        IsCapturing = true;
        _modbus.FrameSent += OnFrameSent;
        _modbus.FrameReceived += OnFrameReceived;
    }

    [RelayCommand]
    private void StopCapture()
    {
        if (!IsCapturing) return;
        IsCapturing = false;
        _modbus.FrameSent -= OnFrameSent;
        _modbus.FrameReceived -= OnFrameReceived;
        lock (_pendingLock) _pendingFrames.Clear();
    }

    [RelayCommand]
    private void Clear()
    {
        lock (_pendingLock) _pendingFrames.Clear();
        Frames.Clear();
    }

    public void Flush()
    {
        List<ModbusFrameItem> items;
        lock (_pendingLock)
        {
            if (_pendingFrames.Count == 0) return;
            items = [.. _pendingFrames];
            _pendingFrames.Clear();
        }

        foreach (var item in items)
        {
            Frames.Add(item);
        }

        while (Frames.Count > MaxDisplayCount)
            Frames.RemoveAt(0);
    }

    public void Dispose()
    {
        if (IsCapturing)
        {
            _modbus.FrameSent -= OnFrameSent;
            _modbus.FrameReceived -= OnFrameReceived;
        }
    }

    private void OnFrameSent(ModbusRawFrame frame)
    {
        if (!IsCapturing) return;
        if (FilterEnabled && frame.SlaveId != FilterSlaveId) return;
        var item = new ModbusFrameItem(DateTime.Now, "TX", frame.SlaveId, frame.Data);
        lock (_pendingLock) _pendingFrames.Enqueue(item);
    }

    private void OnFrameReceived(ModbusRawFrame frame)
    {
        if (!IsCapturing) return;
        if (FilterEnabled && frame.SlaveId != FilterSlaveId) return;
        var item = new ModbusFrameItem(DateTime.Now, "RX", frame.SlaveId, frame.Data);
        lock (_pendingLock) _pendingFrames.Enqueue(item);
    }
}
