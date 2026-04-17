using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>
/// 将 ICanBus.FrameReceived 事件按 COB-ID 分发给各订阅者。
/// 线程安全：订阅/取消订阅可在任意线程调用。
/// </summary>
public sealed class CanOpenRouter : ICanOpenRouter, IDisposable
{
    private readonly ICanBus _bus;
    private readonly List<Subscription> _subscriptions = [];
    private readonly Lock _lock = new();
    private Subscription[] _snapshot = [];

    public CanOpenRouter(ICanBus bus)
    {
        _bus = bus;
        _bus.FrameReceived += Dispatch;
    }

    public IDisposable Subscribe(uint cobId, Action<CanFrame> handler)
        => Subscribe(f => f.Id == cobId, handler);

    public IDisposable Subscribe(Func<CanFrame, bool> predicate, Action<CanFrame> handler)
    {
        var sub = new Subscription(predicate, handler, this);
        lock (_lock)
        {
            _subscriptions.Add(sub);
            _snapshot = [.. _subscriptions];
        }

        return sub;
    }

    private void Dispatch(CanFrame frame)
    {
        var current = _snapshot;
        foreach (var sub in current)
            if (sub.Predicate(frame))
                sub.Handler(frame);
    }

    private void Remove(Subscription sub)
    {
        lock (_lock)
        {
            _subscriptions.Remove(sub);
            _snapshot = [.. _subscriptions];
        }
    }

    public void Dispose() => _bus.FrameReceived -= Dispatch;

    private sealed class Subscription(
        Func<CanFrame, bool> predicate,
        Action<CanFrame> handler,
        CanOpenRouter owner) : IDisposable
    {
        public Func<CanFrame, bool> Predicate { get; } = predicate;
        public Action<CanFrame> Handler { get; } = handler;
        public void Dispose() => owner.Remove(this);
    }
}
