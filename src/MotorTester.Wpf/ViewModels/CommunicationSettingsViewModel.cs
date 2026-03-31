using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class CommunicationSettingsViewModel : ObservableObject
{
    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly CommunicationConnectService _connectService;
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
        CommunicationConnectService connectService,
        ILogger<CommunicationSettingsViewModel> logger)
    {
        _canBus = canBus;
        _modbus = modbus;
        _connectService = connectService;
        _logger = logger;

        var snapshot = _connectService.GetSnapshot();
        DeviceIndex = snapshot.DeviceIndex;
        Channel = snapshot.Channel;
        SelectedBaudRate = snapshot.BaudRate;
        ModbusPortName = snapshot.ModbusPortName;
        ModbusBaudRate = snapshot.ModbusBaudRate;

        RefreshPorts();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var port in _connectService.GetAvailablePorts())
            AvailablePorts.Add(port);
    }

    [RelayCommand]
    private async Task CanConnectAsync()
    {
        try
        {
            await _connectService.ConnectCanAndSaveAsync(DeviceIndex, Channel, SelectedBaudRate);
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
            await _connectService.ConnectModbusAndSaveAsync(ModbusPortName, ModbusBaudRate);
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
