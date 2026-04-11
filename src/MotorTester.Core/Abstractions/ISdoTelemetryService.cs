namespace MotorTester.Core.Abstractions;

public interface ISdoTelemetryService
{
    IDisposable RegisterNode(byte nodeId, string owner);
}
