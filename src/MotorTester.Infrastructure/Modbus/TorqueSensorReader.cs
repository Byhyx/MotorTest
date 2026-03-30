using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Infrastructure.Modbus;

/// <summary>
/// 扭矩传感器读取实现。
/// 寄存器读取协议固定为 FC03 + 0x0000 + 6。
/// </summary>
public sealed class TorqueSensorReader : ITorqueSensorReader
{
    private readonly IModbusClient _modbus;

    public TorqueSensorReader(IModbusClient modbus)
    {
        _modbus = modbus;
    }

    public async Task<TorqueSensorReading> ReadAsync(byte slaveId, CancellationToken ct = default)
    {
        var registers = await _modbus.ReadHoldingRegistersAsync(
            slaveId,
            TorqueSensorRegisterParser.DefaultStartAddress,
            TorqueSensorRegisterParser.DefaultRegisterCount,
            ModbusPriority.Normal,
            ct);

        return TorqueSensorRegisterParser.Parse(registers);
    }
}
