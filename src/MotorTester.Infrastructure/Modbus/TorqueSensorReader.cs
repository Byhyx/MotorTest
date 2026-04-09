using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;
using System.IO;

namespace MotorTester.Infrastructure.Modbus;

/// <summary>
/// 扭矩传感器读取实现。
/// 寄存器读取协议固定为 FC03 + 0x0000 + 6。
/// </summary>
public sealed class TorqueSensorReader : ITorqueSensorReader
{
    private static readonly TimeSpan MinReadInterval = TimeSpan.FromMilliseconds(200);
    private const int MaxReadAttempts = 3;
    private const int RetryDelayMs = 120;

    private readonly IModbusClient _modbus;
    private readonly RequestIntervalGate _readGate = new(MinReadInterval);

    public TorqueSensorReader(IModbusClient modbus)
    {
        _modbus = modbus;
    }

    public Task<TorqueSensorReading> ReadAsync(byte slaveId, CancellationToken ct = default)
        => ReadAsync(slaveId, ModbusPriority.Normal, ct);

    public async Task<TorqueSensorReading> ReadAsync(byte slaveId, ModbusPriority priority, CancellationToken ct = default)
    {
        return await _readGate.RunAsync(async innerCt =>
        {
            Exception? lastError = null;
            for (var attempt = 1; attempt <= MaxReadAttempts; attempt++)
            {
                try
                {
                    var registers = await _modbus.ReadHoldingRegistersAsync(
                        slaveId,
                        TorqueSensorRegisterParser.DefaultStartAddress,
                        TorqueSensorRegisterParser.DefaultRegisterCount,
                        priority,
                        innerCt);

                    return TorqueSensorRegisterParser.Parse(registers);
                }
                catch (Exception ex) when (IsTransientReadError(ex) && attempt < MaxReadAttempts)
                {
                    lastError = ex;
                    await Task.Delay(RetryDelayMs * attempt, innerCt).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    break;
                }
            }

            throw new InvalidOperationException(
                $"扭矩传感器读取失败(已重试{MaxReadAttempts - 1}次): {lastError?.Message ?? "未知错误"}",
                lastError);
        }, ct);
    }

    private static bool IsTransientReadError(Exception ex)
        => ex is TimeoutException or IOException or InvalidDataException;
}
