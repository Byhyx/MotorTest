using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CANopen SDO 客户端 (CIA301 §7.2.4) — 仅支持 Expedited 传输</summary>
public interface ISdoClient
{
    /// <summary>SDO 读取（Upload）</summary>
    Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default);

    /// <summary>SDO 写入（Download）</summary>
    Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default);
}
