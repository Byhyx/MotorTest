using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class ConnectionViewModel : ObservableObject
{
    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly CommunicationConnectService _connectService;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ConnectionViewModel> _logger;

    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private BaudRate _selectedBaudRate = BaudRate.Baud500K;
    [ObservableProperty] private string _statusText = "Disconnected";
    [ObservableProperty] private bool _isConnected;

    [ObservableProperty] private string _modbusPortName = "";
    [ObservableProperty] private int _modbusBaudRate = 9600;
    [ObservableProperty] private bool _isModbusConnected;
    [ObservableProperty] private string _modbusStatusText = "Disconnected";

    public BaudRate[] BaudRates { get; } = Enum.GetValues<BaudRate>();
    public int[] ModbusBaudRates { get; } = [9600, 19200, 38400, 57600, 115200];
    public ObservableCollection<string> AvailablePorts { get; } = [];

    public ConnectionViewModel(
        ICanBus canBus,
        IModbusClient modbus,
        CommunicationConnectService connectService,
        IUiDispatcher dispatcher,
        ILogger<ConnectionViewModel> logger)
    {
        _canBus = canBus;
        _modbus = modbus;
        _connectService = connectService;
        _dispatcher = dispatcher;
        _logger = logger;

        var snapshot = _connectService.GetSnapshot();
        DeviceIndex = snapshot.DeviceIndex;
        Channel = snapshot.Channel;
        SelectedBaudRate = snapshot.BaudRate;
        ModbusPortName = snapshot.ModbusPortName;
        ModbusBaudRate = snapshot.ModbusBaudRate;

        _canBus.StatusChanged += OnStatusChanged;
        _modbus.StatusChanged += OnModbusStatusChanged;
        RefreshPorts();
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        try
        {
            StatusText = "Connecting...";
            await _connectService.ConnectCanAndSaveAsync(DeviceIndex, Channel, SelectedBaudRate);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CAN connection failed");
            StatusText = $"Connect failed: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect()
    {
        _canBus.Close();
    }

    [RelayCommand]
    private void ImportConfig()
    {
        ImportConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void ExportConfig()
    {
        ExportConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var port in _connectService.GetAvailablePorts())
            AvailablePorts.Add(port);
    }

    [RelayCommand(CanExecute = nameof(CanModbusConnect))]
    private async Task ModbusConnectAsync()
    {
        try
        {
            ModbusStatusText = "Connecting...";
            await _connectService.ConnectModbusAndSaveAsync(ModbusPortName, ModbusBaudRate);
        }
        catch (Exception ex)
        {
            ModbusStatusText = $"Connect failed: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModbusDisconnect))]
    private void ModbusDisconnect()
    {
        _modbus.Disconnect();
    }

    [RelayCommand]
    private void OpenCommunicationSettings()
    {
        var window = new Views.CommunicationSettingsWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
            DataContext = this
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OpenFirmwareUpdate()
    {
        FirmwareUpdateRequested?.Invoke();
    }

    public event Action? ImportConfigRequested;
    public event Action? ExportConfigRequested;
    public event Action? FirmwareUpdateRequested;

    private bool CanConnect() => !IsConnected;
    private bool CanDisconnect() => IsConnected;
    private bool CanModbusConnect() => !IsModbusConnected;
    private bool CanModbusDisconnect() => IsModbusConnected;

    private void OnStatusChanged(CanBusStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsConnected = status == CanBusStatus.Connected;
            StatusText  = status switch
            {
                CanBusStatus.Connected    => $"Connected DEV{DeviceIndex} CH{Channel} {SelectedBaudRate}",
                CanBusStatus.Disconnected => "Disconnected",
                CanBusStatus.Error        => "Transmission error",
                _                         => "Unknown status"
            };
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnModbusStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsModbusConnected = status == ModbusConnectionStatus.Connected;
            var cfg = _modbus.CurrentConfig;
            ModbusStatusText = status switch
            {
                ModbusConnectionStatus.Connected => cfg != null ? $"Connected {cfg.PortName}" : "Connected",
                ModbusConnectionStatus.Disconnected => "Disconnected",
                ModbusConnectionStatus.Error => "Connection error",
                _ => "Unknown status"
            };
            ModbusConnectCommand.NotifyCanExecuteChanged();
            ModbusDisconnectCommand.NotifyCanExecuteChanged();
        });
    }
}

