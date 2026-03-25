using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf.ViewModels;

/// <summary>
/// 扭矩传感器实时监控器。
/// 仅在“启用扭矩传感器”且 Modbus 已连接时，以 100ms 周期读取。
/// </summary>
public partial class TorqueSensorRealtimeMonitor : ObservableObject, IDisposable
{
    private const int PollIntervalMs = 100;
    private const string StatusDisabled = "未启用";
    private const string StatusDisconnected = "未连接";
    private const string StatusReading = "读取中";
    private const string StatusFailed = "读取失败";

    private readonly ITorqueSensorReader _reader;
    private readonly IModbusClient _modbus;
    private readonly IUiDispatcher _dispatcher;
    private readonly object _syncRoot = new();

    private CancellationTokenSource? _pollCts;
    private Task _pollTask = Task.CompletedTask;

    [ObservableProperty] private bool _isSensorEnabled;
    [ObservableProperty] private byte _slaveId = 2;
    [ObservableProperty] private bool _isPolling;
    [ObservableProperty] private bool _hasValue;
    [ObservableProperty] private double _torque;
    [ObservableProperty] private double _speed;
    [ObservableProperty] private double _power;
    [ObservableProperty] private string _statusText = StatusDisabled;

    public bool IsVisible => IsSensorEnabled;

    public TorqueSensorRealtimeMonitor(ITorqueSensorReader reader, IModbusClient modbus, IUiDispatcher dispatcher)
    {
        _reader = reader;
        _modbus = modbus;
        _dispatcher = dispatcher;
        _modbus.StatusChanged += OnModbusStatusChanged;
        RefreshPollingState();
    }

    public void SetConfiguration(bool sensorEnabled, byte slaveId)
    {
        if (slaveId == 0)
            slaveId = 2;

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

    private void OnModbusStatusChanged(ModbusConnectionStatus _)
    {
        RefreshPollingState();
    }

    private void RefreshPollingState()
    {
        lock (_syncRoot)
        {
            var shouldPoll = IsSensorEnabled && _modbus.Status == ModbusConnectionStatus.Connected;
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
        });
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(PollIntervalMs));

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    var reading = await _reader.ReadAsync(SlaveId, ct);
                    _dispatcher.Invoke(() =>
                    {
                        Torque = reading.Torque;
                        Speed = reading.Speed;
                        Power = reading.Power;
                        HasValue = true;
                        StatusText = StatusReading;
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    _dispatcher.Invoke(() =>
                    {
                        HasValue = false;
                        StatusText = StatusFailed;
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation by design.
        }
    }

    public void Dispose()
    {
        _modbus.StatusChanged -= OnModbusStatusChanged;

        lock (_syncRoot)
        {
            StopPollingLocked();
        }
    }
}
