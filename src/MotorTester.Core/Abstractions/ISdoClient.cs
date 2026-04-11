using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CANopen SDO client (expedited only).</summary>
public interface ISdoClient
{
    /// <summary>SDO read (upload).</summary>
    Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default);

    /// <summary>SDO read (upload) with scheduling options.</summary>
    Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct = default);

    /// <summary>SDO write (download).</summary>
    Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default);

    /// <summary>SDO write (download) with scheduling options.</summary>
    Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct = default);
}
