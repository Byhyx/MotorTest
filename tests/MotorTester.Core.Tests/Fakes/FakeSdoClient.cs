using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Fakes;

public class FakeSdoClient : ISdoClient
{
    public List<(byte NodeId, OdAddress Address, byte[] Data)> Writes { get; } = new();

    /// <summary>可选：返回 null 表示成功，否则返回失败结果。</summary>
    public Func<byte, OdAddress, byte[], SdoResult?>? WriteHandler { get; set; }

    public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default)
        => Task.FromResult(SdoResult.Fail(SdoAbortCode.ObjectDoesNotExist));

    public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct = default)
        => ReadAsync(nodeId, address, ct);

    public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (Writes)
            Writes.Add((nodeId, address, data.ToArray()));

        var failure = WriteHandler?.Invoke(nodeId, address, data);
        return Task.FromResult(failure ?? SdoResult.Ok([]));
    }

    public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct = default)
        => WriteAsync(nodeId, address, data, ct);
}
