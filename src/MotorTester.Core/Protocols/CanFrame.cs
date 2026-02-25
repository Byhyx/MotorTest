namespace MotorTester.Core.Protocols;

public readonly record struct CanFrame(
    uint Id,
    byte[] Data,
    bool IsExtended = false,
    bool IsRemote = false)
{
    public int DataLength => Data?.Length ?? 0;
}
