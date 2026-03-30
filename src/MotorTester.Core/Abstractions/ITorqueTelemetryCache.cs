namespace MotorTester.Core.Abstractions;

/// <summary>
/// 扭矩传感器遥测缓存。
/// 按从站保存最新一条采样数据，供不同业务复用，减少重复串口读取。
/// </summary>
public interface ITorqueTelemetryCache
{
    void Update(byte slaveId, TorqueSensorReading reading, DateTime sampledAtUtc);

    bool TryGetLatest(byte slaveId, out TorqueSensorReading reading, out DateTime sampledAtUtc);
}

