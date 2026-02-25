using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CANopen 消息路由器 — 将原始帧按 COB-ID 分发给各服务</summary>
public interface ICanOpenRouter
{
    /// <summary>订阅指定 COB-ID 的帧（精确匹配）</summary>
    IDisposable Subscribe(uint cobId, Action<CanFrame> handler);

    /// <summary>订阅满足条件的帧</summary>
    IDisposable Subscribe(Func<CanFrame, bool> predicate, Action<CanFrame> handler);
}
