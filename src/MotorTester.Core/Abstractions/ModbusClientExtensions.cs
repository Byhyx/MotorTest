namespace MotorTester.Core.Abstractions;

/// <summary>
/// IModbusClient 扩展方法，提供默认参数的便利调用
/// </summary>
public static class ModbusClientExtensions
{
    public static Task<ushort[]> ReadHoldingRegistersAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        ushort count,
        CancellationToken ct = default)
        => client.ReadHoldingRegistersAsync(slaveId, startAddress, count, ModbusPriority.Normal, ct);

    public static Task<ushort[]> ReadInputRegistersAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        ushort count,
        CancellationToken ct = default)
        => client.ReadInputRegistersAsync(slaveId, startAddress, count, ModbusPriority.Normal, ct);

    public static Task<bool[]> ReadCoilsAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        ushort count,
        CancellationToken ct = default)
        => client.ReadCoilsAsync(slaveId, startAddress, count, ModbusPriority.Normal, ct);

    public static Task<bool[]> ReadDiscreteInputsAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        ushort count,
        CancellationToken ct = default)
        => client.ReadDiscreteInputsAsync(slaveId, startAddress, count, ModbusPriority.Normal, ct);

    public static Task WriteRegisterAsync(
        this IModbusClient client,
        byte slaveId,
        ushort address,
        ushort value,
        CancellationToken ct = default)
        => client.WriteRegisterAsync(slaveId, address, value, ModbusPriority.Normal, ct);

    public static Task WriteRegistersAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        ushort[] values,
        CancellationToken ct = default)
        => client.WriteRegistersAsync(slaveId, startAddress, values, ModbusPriority.Normal, ct);

    public static Task WriteCoilAsync(
        this IModbusClient client,
        byte slaveId,
        ushort address,
        bool value,
        CancellationToken ct = default)
        => client.WriteCoilAsync(slaveId, address, value, ModbusPriority.Normal, ct);

    public static Task WriteCoilsAsync(
        this IModbusClient client,
        byte slaveId,
        ushort startAddress,
        bool[] values,
        CancellationToken ct = default)
        => client.WriteCoilsAsync(slaveId, startAddress, values, ModbusPriority.Normal, ct);
}
