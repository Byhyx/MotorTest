namespace MotorTester.Core.Abstractions;

/// <summary>
/// 扭矩传感器读取结果。
/// </summary>
public readonly record struct TorqueSensorReading(double Torque, double Speed, double Power);

/// <summary>
/// 扭矩传感器读取接口。
/// 读取参数固定为 FC03, 起始地址 0x0000, 连续 6 个寄存器；调用方仅提供从站号。
/// </summary>
public interface ITorqueSensorReader
{
    Task<TorqueSensorReading> ReadAsync(byte slaveId, CancellationToken ct = default);
    Task<TorqueSensorReading> ReadAsync(byte slaveId, ModbusPriority priority, CancellationToken ct = default);
}
