using System.Diagnostics;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>NMT 服务实现 (CIA301 §7.3)</summary>
public sealed class NmtService : INmtService, IDisposable
{
    private readonly ICanBus _bus;
    private readonly ICanOpenRouter _router;
    private readonly Dictionary<byte, NmtState> _states = [];
    private readonly Dictionary<byte, long> _lastHeartbeatTicks = [];
    private readonly Lock _lock = new();
    private readonly int _heartbeatTimeoutMs;
    private readonly ICanTrafficGate? _trafficGate;
    private IDisposable? _subscription;
    private CancellationTokenSource? _cts;

    public event Action<byte, NmtState>? NodeStateChanged;

    public NmtService(ICanBus bus, ICanOpenRouter router, int heartbeatTimeoutMs = 3000, ICanTrafficGate? trafficGate = null)
    {
        _bus = bus;
        _router = router;
        _heartbeatTimeoutMs = heartbeatTimeoutMs;
        _trafficGate = trafficGate;
        // 订阅心跳帧 0x700~0x77F
        _subscription = _router.Subscribe(
            f => f.Id >= 0x700 && f.Id <= 0x77F && f.DataLength >= 1,
            OnHeartbeat);
        // 启动心跳超时检测
        _cts = new CancellationTokenSource();
        _ = RunTimeoutDetectionAsync(_cts.Token);
    }

    public void SendCommand(NmtCommand command, byte nodeId = 0)
    {
        if (_trafficGate?.IsPaused == true)
            return;

        _bus.Send(new CanFrame(0x000, [(byte)command, nodeId]));
    }

    public NmtState GetNodeState(byte nodeId)
    {
        lock (_lock)
            return _states.TryGetValue(nodeId, out var s) ? s : NmtState.Unknown;
    }

    private void OnHeartbeat(CanFrame frame)
    {
        byte nodeId = (byte)(frame.Id - 0x700);
        byte rawState = (byte)(frame.GetByte(0) & 0x7F);
        NmtState state = rawState switch
        {
            0x00 => NmtState.Initializing,
            0x04 => NmtState.Stopped,
            0x05 => NmtState.Operational,
            0x7F => NmtState.PreOperational,
            _    => NmtState.Unknown
        };

        bool changed;
        lock (_lock)
        {
            _lastHeartbeatTicks[nodeId] = Stopwatch.GetTimestamp();
            changed = !_states.TryGetValue(nodeId, out var prev) || prev != state;
            _states[nodeId] = state;
        }

        if (changed) NodeStateChanged?.Invoke(nodeId, state);
    }

    private async Task RunTimeoutDetectionAsync(CancellationToken ct)
    {
        var timeoutTicks = _heartbeatTimeoutMs * Stopwatch.Frequency / 1000;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(500, ct);

            List<byte> timedOutNodes;
            lock (_lock)
            {
                var now = Stopwatch.GetTimestamp();
                timedOutNodes = _lastHeartbeatTicks
                    .Where(kv => _states.TryGetValue(kv.Key, out var s)
                                 && s != NmtState.Unknown
                                 && now - kv.Value > timeoutTicks)
                    .Select(kv => kv.Key)
                    .ToList();
            }

            foreach (var nodeId in timedOutNodes)
            {
                lock (_lock)
                {
                    // 二次确认：可能在上锁期间又收到心跳
                    var now2 = Stopwatch.GetTimestamp();
                    if (_lastHeartbeatTicks.TryGetValue(nodeId, out var lastTick)
                        && now2 - lastTick <= timeoutTicks)
                        continue;

                    _states[nodeId] = NmtState.Unknown;
                }
                NodeStateChanged?.Invoke(nodeId, NmtState.Unknown);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _subscription?.Dispose();
    }
}
