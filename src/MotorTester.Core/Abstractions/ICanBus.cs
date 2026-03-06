using MotorTester.Core.Models;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

public enum CanBusStatus
{
    Disconnected,
    Connected,
    Error
}

public record CanBusStats(long RxCount, long TxCount, long RxDropCount, long TxErrorCount);

public interface ICanBus
{
    Task OpenAsync(CanBusConfig config);
    void Close();
    void Send(CanFrame frame);
    event Action<CanFrame>? FrameReceived;
    event Action<CanFrame>? FrameSent;
    event Action<CanBusStatus>? StatusChanged;
    CanBusStats GetStats();
}
