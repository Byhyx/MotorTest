using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CANopen 节点管理器 — 心跳监控 (CIA301 §7.2.8)</summary>
public interface INodeManager
{
    /// <summary>开始监控指定节点的心跳</summary>
    void StartMonitoring(byte nodeId, int timeoutMs);

    /// <summary>停止监控</summary>
    void StopMonitoring(byte nodeId);

    /// <summary>节点超时事件</summary>
    event Action<byte>? NodeTimeout;

    /// <summary>节点恢复事件</summary>
    event Action<byte>? NodeRecovered;
}
