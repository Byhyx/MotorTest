using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>NMT 服务实现 (CIA301 §7.3)</summary>
public sealed class NmtService : INmtService
{
    private readonly ICanBus _bus;
    private readonly ICanOpenRouter _router;
    private readonly Dictionary<byte, NmtState> _states = [];
    private readonly Lock _lock = new();
    private IDisposable? _subscription;

    public event Action<byte, NmtState>? NodeStateChanged;

    public NmtService(ICanBus bus, ICanOpenRouter router)
    {
        _bus = bus;
        _router = router;
        // 订阅心跳帧 0x700~0x77F
        _subscription = _router.Subscribe(
            f => f.Id >= 0x700 && f.Id <= 0x77F && f.DataLength >= 1,
            OnHeartbeat);
    }

    public void SendCommand(NmtCommand command, byte nodeId = 0)
    {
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
            changed = !_states.TryGetValue(nodeId, out var prev) || prev != state;
            _states[nodeId] = state;
        }

        if (changed) NodeStateChanged?.Invoke(nodeId, state);
    }

    public void Dispose() => _subscription?.Dispose();
}
