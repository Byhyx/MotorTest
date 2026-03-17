namespace MotorTester.Core.Configuration;

/// <summary>
/// 协议时序配置（可通过 appsettings.yaml 调整）
/// </summary>
public sealed class ProtocolTimings
{
    /// <summary>测试序列阈值检查和数据采集轮询间隔 ms</summary>
    public int TestSequencePollingMs { get; init; } = 200;

    /// <summary>速度归零判定阈值 rpm</summary>
    public int VelocityZeroThresholdRpm { get; init; } = 5;

    /// <summary>等待速度归零超时 ms</summary>
    public int VelocityZeroTimeoutMs { get; init; } = 5000;

    /// <summary>速度归零轮询间隔 ms</summary>
    public int VelocityZeroPollingMs { get; init; } = 50;

    /// <summary>位置到位检测轮询间隔 ms</summary>
    public int PositionArrivalPollingMs { get; init; } = 20;
}
