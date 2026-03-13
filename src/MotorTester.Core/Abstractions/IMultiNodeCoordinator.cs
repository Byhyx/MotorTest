namespace MotorTester.Core.Abstractions;

public interface IMultiNodeCoordinator
{
    event Action<string>? StatusChanged;
    bool IsRunning { get; }

    Task EnableNodesAsync(byte[] nodeIds, CancellationToken ct = default);
    Task DisableNodesAsync(byte[] nodeIds, CancellationToken ct = default);
    Task FaultResetNodesAsync(byte[] nodeIds, CancellationToken ct = default);
    Task SetZeroAsync(byte[] nodeIds, CancellationToken ct = default);
    Task SetVelocityAsync(byte[] nodeIds, int rpm, CancellationToken ct = default);
    Task StopAsync(byte[] nodeIds, CancellationToken ct = default);

    Task ConfigureRpdoAsync(byte[] nodeIds, CancellationToken ct = default);
    void StartPositionSequence(byte[] nodeIds, List<Dictionary<byte, int>> positionList, int tolerance, int cycles, int velocity, int accelMs, int decelMs);
    void StopPositionSequence();

    Task ConfigureInterpolationAsync(byte[] nodeIds, int periodMs, CancellationToken ct = default);
    void StartInterpolation(byte[] nodeIds, List<Dictionary<byte, int>> positionList, int periodMs);
    void StopInterpolation();
}
