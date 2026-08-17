using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;

namespace MotorTester.Wpf.ViewModels;

/// <summary>
/// 扭矩传感器实时监控器。
/// 仅在“启用扭矩传感器”且 Modbus 已连接时，按统一配置周期读取。
/// </summary>
public partial class TorqueSensorRealtimeMonitor : ObservableObject, IDisposable
{
    private const int ReadTimeoutMs = 500;
    private const string StatusDisabled = "未启用";
    private const string StatusDisconnected = "未连接";
    private const string StatusPaused = "已暂停";
    private const string StatusReading = "读取中";
    private const string StatusFailed = "读取失败";
    private const string StatusCached = "缓存数据";
    private static readonly object GlobalPauseLock = new();
    private static int _globalPauseRefCount;
    private static event Action? GlobalPauseChanged;

    private readonly ITorqueSensorReader _reader;
    private readonly IModbusClient _modbus;
    private readonly IUiDispatcher _dispatcher;
    private readonly ITorqueTelemetryCache _telemetryCache;
    private readonly object _syncRoot = new();
    private readonly int _pollIntervalMs;

    private CancellationTokenSource? _pollCts;
    private Task _pollTask = Task.CompletedTask;

    [ObservableProperty] private bool _isSensorEnabled;
    [ObservableProperty] private byte _slaveId = 1;
    [ObservableProperty] private bool _isPolling;
    [ObservableProperty] private bool _isExternallyPaused;
    [ObservableProperty] private bool _hasValue;
    [ObservableProperty] private double _torque;
    [ObservableProperty] private double _speed;
    [ObservableProperty] private double _power;
    [ObservableProperty] private string _statusText = StatusDisabled;

    public bool IsVisible => IsSensorEnabled;

    public static IDisposable PauseAllPolling()
    {
        lock (GlobalPauseLock)
        {
            _globalPauseRefCount++;
        }

        NotifyGlobalPauseChanged();
        return new GlobalPauseScope();
    }

    public TorqueSensorRealtimeMonitor(
        ITorqueSensorReader reader,
        IModbusClient modbus,
        IUiDispatcher dispatcher,
        ITorqueTelemetryCache telemetryCache,
        ProtocolTimings timings)
    {
        _reader = reader;
        _modbus = modbus;
        _dispatcher = dispatcher;
        _telemetryCache = telemetryCache;
        _pollIntervalMs = Math.Clamp(timings.ModbusReadPollingMs, 100, 5000);
        GlobalPauseChanged += OnGlobalPauseChanged;
        _modbus.StatusChanged += OnModbusStatusChanged;
        RefreshPollingState();
    }

    public void SetConfiguration(bool sensorEnabled, byte slaveId)
    {
        if (slaveId == 0)
            slaveId = 1;

        _dispatcher.Invoke(() =>
        {
            var visibilityChanged = IsSensorEnabled != sensorEnabled;

            IsSensorEnabled = sensorEnabled;
            SlaveId = slaveId;

            if (visibilityChanged)
                OnPropertyChanged(nameof(IsVisible));
        });

        RefreshPollingState();
    }

    public void SetExternalPause(bool paused)
    {
        _dispatcher.Invoke(() => IsExternallyPaused = paused);
        RefreshPollingState();
    }

    private void OnModbusStatusChanged(ModbusConnectionStatus _)
    {
        RefreshPollingState();
    }

    private void OnGlobalPauseChanged()
    {
        RefreshPollingState();
    }

    private void RefreshPollingState()
    {
        lock (_syncRoot)
        {
            var shouldPoll = IsSensorEnabled
                && _modbus.Status == ModbusConnectionStatus.Connected
                && !IsExternallyPaused
                && !IsGlobalPaused();
            if (shouldPoll)
                StartPollingLocked();
            else
                StopPollingLocked();
        }
    }

    private void StartPollingLocked()
    {
        if (_pollCts is not null)
            return;

        _pollCts = new CancellationTokenSource();
        var ct = _pollCts.Token;
        _pollTask = Task.Run(() => PollLoopAsync(ct), ct);

        _dispatcher.Invoke(() =>
        {
            IsPolling = true;
            StatusText = StatusReading;
        });
    }

    private void StopPollingLocked()
    {
        var cts = _pollCts;
        _pollCts = null;

        if (cts is not null)
            cts.Cancel();

        _dispatcher.Invoke(() =>
        {
            IsPolling = false;
            if (!IsSensorEnabled)
            {
                HasValue = false;
                Torque = 0;
                Speed = 0;
                Power = 0;
                StatusText = StatusDisabled;
            }
            else if (_modbus.Status != ModbusConnectionStatus.Connected)
            {
                StatusText = StatusDisconnected;
            }
            else if (IsExternallyPaused || IsGlobalPaused())
            {
                StatusText = StatusPaused;
            }
        });
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_pollIntervalMs));

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(ReadTimeoutMs);

                try
                {
                    var reading = await _reader.ReadAsync(SlaveId, ModbusPriority.Normal, readCts.Token);
                    _telemetryCache.Update(SlaveId, reading, DateTime.UtcNow);
                    _dispatcher.Invoke(() =>
                    {
                        if (_telemetryCache.TryGetLatest(SlaveId, out var cached, out _))
                        {
                            Torque = cached.Torque;
                            Speed = cached.Speed;
                            Power = cached.Power;
                            HasValue = true;
                            StatusText = StatusReading;
                        }
                    });
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // 读取超时，尝试从缓存读取最后一次有效数据
                    _dispatcher.Invoke(() => TryShowCached());
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    _dispatcher.Invoke(() => TryShowCached());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation by design.
        }
    }

    private void TryShowCached()
    {
        if (_telemetryCache.TryGetLatest(SlaveId, out var cached, out _))
        {
            Torque = cached.Torque;
            Speed = cached.Speed;
            Power = cached.Power;
            HasValue = true;
            StatusText = StatusCached;
        }
        else
        {
            StatusText = StatusFailed;
        }
    }

    public void Dispose()
    {
        GlobalPauseChanged -= OnGlobalPauseChanged;
        _modbus.StatusChanged -= OnModbusStatusChanged;

        lock (_syncRoot)
        {
            StopPollingLocked();
        }
    }

    private static bool IsGlobalPaused()
    {
        lock (GlobalPauseLock)
        {
            return _globalPauseRefCount > 0;
        }
    }

    private static void NotifyGlobalPauseChanged()
    {
        GlobalPauseChanged?.Invoke();
    }

    private sealed class GlobalPauseScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            lock (GlobalPauseLock)
            {
                if (_globalPauseRefCount > 0)
                    _globalPauseRefCount--;
            }

            NotifyGlobalPauseChanged();
        }
    }
}
