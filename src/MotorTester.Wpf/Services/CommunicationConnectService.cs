using System.IO.Ports;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Settings;

namespace MotorTester.Wpf.Services;

public readonly record struct CommunicationSettingsSnapshot(
    uint DeviceIndex,
    uint Channel,
    BaudRate BaudRate,
    string ModbusPortName,
    int ModbusBaudRate);

public sealed class CommunicationConnectService
{
    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly ISettingsService _settings;

    public CommunicationConnectService(ICanBus canBus, IModbusClient modbus, ISettingsService settings)
    {
        _canBus = canBus;
        _modbus = modbus;
        _settings = settings;
    }

    public CommunicationSettingsSnapshot GetSnapshot()
    {
        var conn = _settings.Current.Connection;
        var baudRate = Enum.TryParse<BaudRate>(conn.BaudRate, out var parsed) ? parsed : BaudRate.Baud500K;

        return new CommunicationSettingsSnapshot(
            conn.DeviceIndex,
            conn.Channel,
            baudRate,
            conn.ModbusPortName,
            conn.ModbusBaudRate);
    }

    public IReadOnlyList<string> GetAvailablePorts() =>
        SerialPort.GetPortNames().OrderBy(static p => p, StringComparer.OrdinalIgnoreCase).ToArray();

    public async Task ConnectCanAsync(uint deviceIndex, uint channel, BaudRate baudRate)
    {
        await _canBus.OpenAsync(new CanBusConfig
        {
            DeviceIndex = deviceIndex,
            Channel = channel,
            BaudRate = baudRate
        });
    }

    public async Task ConnectCanAndSaveAsync(uint deviceIndex, uint channel, BaudRate baudRate)
    {
        await ConnectCanAsync(deviceIndex, channel, baudRate);

        _settings.Current.Connection.DeviceIndex = deviceIndex;
        _settings.Current.Connection.Channel = channel;
        _settings.Current.Connection.BaudRate = baudRate.ToString();
        await _settings.SaveAsync();
    }

    public async Task ConnectModbusAndSaveAsync(string portName, int baudRate)
    {
        await Task.Run(() => _modbus.Connect(new ModbusConfig
        {
            PortName = portName,
            BaudRate = baudRate
        }));

        _settings.Current.Connection.ModbusPortName = portName;
        _settings.Current.Connection.ModbusBaudRate = baudRate;
        await _settings.SaveAsync();
    }
}
