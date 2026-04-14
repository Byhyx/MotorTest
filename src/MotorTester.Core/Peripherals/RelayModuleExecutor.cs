using MotorTester.Core.Abstractions;
using System.IO;

namespace MotorTester.Core.Peripherals;

public sealed class RelayModuleExecutor
{
    private const int MaxWriteAttempts = 3;
    private const int RetryDelayMs = 120;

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
            await WriteRegisterWithRetryAsync(modbus, normalized.SlaveId, address, value, priority, ct);
        }
    }

    private static async Task WriteRegisterWithRetryAsync(
        IModbusClient modbus,
        byte slaveId,
        ushort address,
        ushort value,
        ModbusPriority priority,
        CancellationToken ct)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= MaxWriteAttempts; attempt++)
        {
            try
            {
                await modbus.WriteRegisterAsync(slaveId, address, value, priority, ct);
                return;
            }
            catch (Exception ex) when (IsTransientWriteError(ex) && attempt < MaxWriteAttempts)
            {
                lastError = ex;
                await Task.Delay(RetryDelayMs * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        throw new InvalidOperationException(
            $"继电器写入失败: slave={slaveId}, register=0x{address:X4}, value={value}, error={lastError?.Message ?? "未知错误"}",
            lastError);
    }

    private static bool IsTransientWriteError(Exception ex)
        => ex is TimeoutException or IOException or InvalidDataException;
}
