using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CANopen NMT 服务 (CIA301 §7.3)</summary>
public interface INmtService
{
    /// <summary>发送 NMT 命令到指定节点（nodeId=0 广播）</summary>
    void SendCommand(NmtCommand command, byte nodeId = 0);

    /// <summary>获取节点当前 NMT 状态</summary>
    NmtState GetNodeState(byte nodeId);

    /// <summary>节点状态变化事件</summary>
    event Action<byte, NmtState>? NodeStateChanged;
}
