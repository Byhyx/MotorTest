namespace MotorTester.Core.Configuration;

/// <summary>
/// 协议时序配置（可通过 appsettings.yaml 调整）
/// </summary>
public sealed class ProtocolTimings
{
    /// <summary>测试序列阈值检查和数据采集轮询间隔 ms</summary>
    public int TestSequencePollingMs { get; init; } = 200;

    /// <summary>Modbus 传感器统一轮询间隔 ms（全局快照写入周期）</summary>
    public int ModbusReadPollingMs { get; init; } = 500;

    /// <summary>Modbus 队列写优先调度：连续写入次数上限（达到后插入一次读取）</summary>
    public int ModbusWriteBurstBeforeRead { get; init; } = 5;

    /// <summary>Modbus 遥测快照最大允许陈旧时间 ms（业务层只读快照）</summary>
    public int ModbusTelemetryCacheMaxAgeMs { get; init; } = 1500;

    /// <summary>速度归零判定阈值 rpm</summary>
    public int VelocityZeroThresholdRpm { get; init; } = 5;

    /// <summary>等待速度归零超时 ms</summary>
    public int VelocityZeroTimeoutMs { get; init; } = 5000;

    /// <summary>速度归零轮询间隔 ms</summary>
    public int VelocityZeroPollingMs { get; init; } = 50;

    /// <summary>位置到位检测轮询间隔 ms</summary>
    public int PositionArrivalPollingMs { get; init; } = 20;
}
