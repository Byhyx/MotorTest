using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Peripherals;

public sealed class RelayModuleExecutor
{
    public Task WriteOffAsync(IModbusClient modbus, RelayModuleConfig config, ModbusPriority priority, CancellationToken ct)
        => WriteRangeAsync(modbus, config, isOn: false, priority, ct);

    public Task WriteOnAsync(IModbusClient modbus, RelayModuleConfig config, ModbusPriority priority, CancellationToken ct)
        => WriteRangeAsync(modbus, config, isOn: true, priority, ct);

    public async Task ExecutePowerCycleAsync(IModbusClient modbus, RelayModuleConfig config, ModbusPriority priority, CancellationToken ct)
    {
        var normalized = config.Normalize();
        await WriteRangeAsync(modbus, normalized, isOn: false, priority, ct);
        await Task.Delay(normalized.OffDelayMs, ct);
        await WriteRangeAsync(modbus, normalized, isOn: true, priority, ct);
    }

    private static async Task WriteRangeAsync(IModbusClient modbus, RelayModuleConfig config, bool isOn, ModbusPriority priority, CancellationToken ct)
    {
        var normalized = config.Normalize();
        var value = isOn ? normalized.OnValue : normalized.OffValue;
        int endAddress = normalized.StartRegister + normalized.Quantity - 1;
        if (endAddress > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(config), "继电器寄存器范围超出 ushort 地址上限。");

        for (ushort i = 0; i < normalized.Quantity; i++)
        {
            ushort address = (ushort)(normalized.StartRegister + i);
            await modbus.WriteRegisterAsync(normalized.SlaveId, address, value, priority, ct);
        }
    }
}
