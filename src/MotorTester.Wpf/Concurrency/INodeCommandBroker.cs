namespace MotorTester.Wpf.Concurrency;

public interface INodeCommandBroker
{
    bool TryAcquire(byte nodeId, NodeTaskKind kind, string owner, out IDisposable? lease);
    string? GetOwner(byte nodeId, NodeTaskKind kind);
    bool IsBusy(byte nodeId, NodeTaskKind kind);
    void ForceReleaseAll(byte nodeId);
}
