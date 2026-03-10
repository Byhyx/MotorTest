using System.Threading.Channels;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Fakes;

public class FakeCanBus : ICanBus
{
    public List<CanFrame> SentFrames { get; } = new();
    public CanBusStatus CurrentStatus { get; private set; } = CanBusStatus.Disconnected;

    public event Action<CanFrame>? FrameReceived;
    public event Action<CanFrame>? FrameSent;
    public event Action<CanBusStatus>? StatusChanged;

    private long _rxCount;
    private long _txCount;

    public Task OpenAsync(CanBusConfig config)
    {
        CurrentStatus = CanBusStatus.Connected;
        StatusChanged?.Invoke(CurrentStatus);
        return Task.CompletedTask;
    }

    public void Close()
    {
        CurrentStatus = CanBusStatus.Disconnected;
        StatusChanged?.Invoke(CurrentStatus);
    }

    public void Send(CanFrame frame)
    {
        SentFrames.Add(frame);
        Interlocked.Increment(ref _txCount);
        FrameSent?.Invoke(frame);
    }

    // 测试辅助：模拟收到一帧
    public void SimulateReceive(CanFrame frame)
    {
        Interlocked.Increment(ref _rxCount);
        FrameReceived?.Invoke(frame);
    }

    public CanBusStats GetStats() =>
        new(Interlocked.Read(ref _rxCount), Interlocked.Read(ref _txCount), 0, 0);
}
