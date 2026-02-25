using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>节点心跳监控 (CIA301 §7.2.8)</summary>
public sealed class NodeManager : INodeManager, IDisposable
{
    private readonly ICanOpenRouter _router;
    private readonly Dictionary<byte, NodeEntry> _nodes = [];
    private readonly Lock _lock = new();
    private IDisposable? _subscription;

    public event Action<byte>? NodeTimeout;
    public event Action<byte>? NodeRecovered;

    public NodeManager(ICanOpenRouter router)
    {
        _router = router;
        _subscription = _router.Subscribe(
            f => f.Id >= 0x700 && f.Id <= 0x77F,
            OnHeartbeat);
    }

    public void StartMonitoring(byte nodeId, int timeoutMs)
    {
        lock (_lock)
        {
            if (_nodes.TryGetValue(nodeId, out var existing))
                existing.Dispose();

            var entry = new NodeEntry(nodeId, timeoutMs, OnNodeTimeout);
            _nodes[nodeId] = entry;
        }
    }

    public void StopMonitoring(byte nodeId)
    {
        lock (_lock)
        {
            if (_nodes.Remove(nodeId, out var entry))
                entry.Dispose();
        }
    }

    private void OnHeartbeat(CanFrame frame)
    {
        byte nodeId = (byte)(frame.Id - 0x700);
        lock (_lock)
        {
            if (_nodes.TryGetValue(nodeId, out var entry))
                entry.Beat(OnNodeRecovered);
        }
    }

    private void OnNodeTimeout(byte nodeId) => NodeTimeout?.Invoke(nodeId);
    private void OnNodeRecovered(byte nodeId) => NodeRecovered?.Invoke(nodeId);

    public void Dispose()
    {
        _subscription?.Dispose();
        lock (_lock)
        {
            foreach (var e in _nodes.Values) e.Dispose();
            _nodes.Clear();
        }
    }

    private sealed class NodeEntry : IDisposable
    {
        private readonly byte _nodeId;
        private readonly int _timeoutMs;
        private readonly Action<byte> _onTimeout;
        private Timer? _timer;
        private volatile bool _timedOut;

        public NodeEntry(byte nodeId, int timeoutMs, Action<byte> onTimeout)
        {
            _nodeId = nodeId;
            _timeoutMs = timeoutMs;
            _onTimeout = onTimeout;
            _timer = new Timer(TimerCallback, null, timeoutMs, Timeout.Infinite);
        }

        public void Beat(Action<byte> onRecovered)
        {
            _timer?.Change(_timeoutMs, Timeout.Infinite);
            if (_timedOut)
            {
                _timedOut = false;
                onRecovered(_nodeId);
            }
        }

        private void TimerCallback(object? _)
        {
            _timedOut = true;
            _onTimeout(_nodeId);
        }

        public void Dispose()
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
