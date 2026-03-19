using System.Collections.ObjectModel;
using System.IO.Ports;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Settings;

namespace MotorTester.Wpf.ViewModels;

public partial class ConnectionViewModel : ObservableObject
{
    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ConnectionViewModel> _logger;

    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private BaudRate _selectedBaudRate = BaudRate.Baud500K;
    [ObservableProperty] private string _statusText = "未连接";
    [ObservableProperty] private bool _isConnected;

    [ObservableProperty] private string _modbusPortName = "";
    [ObservableProperty] private int _modbusBaudRate = 9600;
    [ObservableProperty] private bool _isModbusConnected;
    [ObservableProperty] private string _modbusStatusText = "未连接";

    public BaudRate[] BaudRates { get; } = Enum.GetValues<BaudRate>();
    public int[] ModbusBaudRates { get; } = [9600, 19200, 38400, 57600, 115200];
    public ObservableCollection<string> AvailablePorts { get; } = [];

    public ConnectionViewModel(ICanBus canBus, IModbusClient modbus, ISettingsService settings, IUiDispatcher dispatcher, ILogger<ConnectionViewModel> logger)
    {
        _canBus = canBus;
        _modbus = modbus;
        _settings = settings;
        _dispatcher = dispatcher;
        _logger = logger;

        var conn = settings.Current.Connection;
        DeviceIndex = conn.DeviceIndex;
        Channel = conn.Channel;
        SelectedBaudRate = Enum.TryParse<BaudRate>(conn.BaudRate, out var br) ? br : BaudRate.Baud500K;

        var pcCfg = settings.Current.PowerCycle;
        ModbusPortName = pcCfg.ModbusPortName;
        ModbusBaudRate = pcCfg.ModbusBaudRate;

        _canBus.StatusChanged += OnStatusChanged;
        _modbus.StatusChanged += OnModbusStatusChanged;
        RefreshPorts();
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        try
        {
            StatusText = "连接中...";
            var config = new CanBusConfig
            {
                DeviceIndex = DeviceIndex,
                Channel     = Channel,
                BaudRate    = SelectedBaudRate
            };
            _logger.LogInformation("开始连接CAN总线 DevIndex={DevIndex} Channel={Channel} BaudRate={BaudRate}",
                DeviceIndex, Channel, SelectedBaudRate);
            await _canBus.OpenAsync(config);

            _settings.Current.Connection.DeviceIndex = DeviceIndex;
            _settings.Current.Connection.Channel     = Channel;
            _settings.Current.Connection.BaudRate    = SelectedBaudRate.ToString();
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CAN总线连接失败");
            StatusText = $"连接失败: {ex.Message}";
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
        foreach (var port in SerialPort.GetPortNames())
            AvailablePorts.Add(port);
    }

    [RelayCommand(CanExecute = nameof(CanModbusConnect))]
    private async Task ModbusConnectAsync()
    {
        try
        {
            ModbusStatusText = "连接中...";
            await Task.Run(() => _modbus.Connect(new ModbusConfig
            {
                PortName = ModbusPortName,
                BaudRate = ModbusBaudRate
            }));
            _settings.Current.PowerCycle.ModbusPortName = ModbusPortName;
            _settings.Current.PowerCycle.ModbusBaudRate = ModbusBaudRate;
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            ModbusStatusText = $"连接失败: {ex.Message}";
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
                CanBusStatus.Connected    => $"已连接  DEV{DeviceIndex} CH{Channel} {SelectedBaudRate}",
                CanBusStatus.Disconnected => "未连接",
                CanBusStatus.Error        => "发送错误",
                _                         => "未知状态"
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
                ModbusConnectionStatus.Connected => cfg != null ? $"已连接 {cfg.PortName}" : "已连接",
                ModbusConnectionStatus.Disconnected => "未连接",
                ModbusConnectionStatus.Error => "连接错误",
                _ => "未知状态"
            };
            ModbusConnectCommand.NotifyCanExecuteChanged();
            ModbusDisconnectCommand.NotifyCanExecuteChanged();
        });
    }
}
