using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Settings;

namespace MotorTester.Wpf.ViewModels;

public partial class CommunicationSettingsViewModel : ObservableObject
{
    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<CommunicationSettingsViewModel> _logger;

    // CAN
    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private BaudRate _selectedBaudRate = BaudRate.Baud500K;

    public BaudRate[] BaudRates { get; } = Enum.GetValues<BaudRate>();

    // Modbus
    [ObservableProperty] private string _modbusPortName = "";
    [ObservableProperty] private int _modbusBaudRate = 9600;

    public int[] ModbusBaudRates { get; } = [9600, 19200, 38400, 57600, 115200];
    public ObservableCollection<string> AvailablePorts { get; } = [];

    public CommunicationSettingsViewModel(
        ICanBus canBus,
        IModbusClient modbus,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ILogger<CommunicationSettingsViewModel> logger)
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

        RefreshPorts();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var port in SerialPort.GetPortNames())
            AvailablePorts.Add(port);
    }

    [RelayCommand]
    private async Task CanConnectAsync()
    {
        try
        {
            var config = new CanBusConfig
            {
                DeviceIndex = DeviceIndex,
                Channel = Channel,
                BaudRate = SelectedBaudRate
            };
            await _canBus.OpenAsync(config);

            _settings.Current.Connection.DeviceIndex = DeviceIndex;
            _settings.Current.Connection.Channel = Channel;
            _settings.Current.Connection.BaudRate = SelectedBaudRate.ToString();
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CAN连接失败");
            MessageBox.Show($"CAN连接失败: {ex.Message}", "连接错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void CanDisconnect()
    {
        _canBus.Close();
    }

    [RelayCommand]
    private async Task ModbusConnectAsync()
    {
        try
        {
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
            _logger.LogError(ex, "Modbus连接失败");
            MessageBox.Show($"Modbus连接失败: {ex.Message}", "连接错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void ModbusDisconnect()
    {
        _modbus.Disconnect();
    }
}
