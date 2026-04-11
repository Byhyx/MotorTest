using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

public interface ISdoSnapshotStore
{
    event Action<NodeSdoSnapshot>? SnapshotUpdated;

    bool TryGetLatest(byte nodeId, out NodeSdoSnapshot snapshot);
}

public enum SdoFieldQuality
{
    Invalid = 0,
    Fresh = 1,
    Stale = 2
}

public readonly record struct SdoFieldSnapshot(
    OdAddress Address,
    byte[] Data,
    DateTime SampledAtUtc,
    SdoFieldQuality Quality);

public sealed record NodeSdoSnapshot
{
    public byte NodeId { get; init; }

    public MotorRealtimeData MotorData { get; init; } = MotorRealtimeData.Empty;

    public DateTime UpdatedAtUtc { get; init; } = DateTime.UtcNow;

    public IReadOnlyDictionary<OdAddress, SdoFieldSnapshot> Fields { get; init; } =
        new Dictionary<OdAddress, SdoFieldSnapshot>();

    public bool TryGetField(OdAddress address, out SdoFieldSnapshot field)
        => Fields.TryGetValue(address, out field);
}
