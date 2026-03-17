using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>
/// SDO 客户端 — Expedited 传输 (CIA301 §7.2.4.3.2)
/// COB-ID: 客户端→服务器 0x600+nodeId，服务器→客户端 0x580+nodeId
/// 同一节点的 SDO 请求通过节点级 SemaphoreSlim 串行化，不同节点可并发。
/// </summary>
public sealed class SdoClient : ISdoClient
{
    private readonly ICanBus _bus;
    private readonly ICanOpenRouter _router;
    private readonly int _timeoutMs;
    private readonly ILogger<SdoClient> _logger;

    // 每个节点独立的串行锁，不同节点之间完全并发
    private readonly ConcurrentDictionary<byte, SemaphoreSlim> _nodeLocks = new();

    private const byte CmdInitiateUpload    = 0x40;
    private const byte CmdInitiateDownload1 = 0x2F;
    private const byte CmdInitiateDownload2 = 0x2B;
    private const byte CmdInitiateDownload4 = 0x23;
    private const byte CmdAbort             = 0x80;

    public SdoClient(ICanBus bus, ICanOpenRouter router, int timeoutMs = 5000)
    {
        _bus       = bus;
        _router    = router;
        _timeoutMs = timeoutMs;
        _logger    = null!;
    }

    public SdoClient(ICanBus bus, ICanOpenRouter router, ILogger<SdoClient> logger, int timeoutMs = 5000)
    {
        _bus       = bus;
        _router    = router;
        _timeoutMs = timeoutMs;
        _logger    = logger;
    }

    public async Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default)
    {
        var sem = GetNodeLock(nodeId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<SdoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint responseCobId = 0x580u + nodeId;

            using var sub = _router.Subscribe(responseCobId, frame => HandleReadResponse(frame, address, tcs));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeoutMs);
            cts.Token.Register(() =>
            {
                _logger?.LogError("SDO读取超时 NodeId=0x{NodeId:X2} Index=0x{Index:X4} SubIndex=0x{SubIndex:X2}",
                    nodeId, address.Index, address.SubIndex);
                tcs.TrySetResult(SdoResult.Fail(SdoAbortCode.SdoProtocolTimedOut));
            });

            _bus.Send(BuildReadRequest(nodeId, address));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default)
    {
        if (data.Length > 4)
            throw new ArgumentException("Expedited SDO 最多支持 4 字节", nameof(data));

        var sem = GetNodeLock(nodeId);
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<SdoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint responseCobId = 0x580u + nodeId;

            using var sub = _router.Subscribe(responseCobId, frame => HandleWriteResponse(frame, address, tcs));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeoutMs);
            cts.Token.Register(() =>
            {
                _logger?.LogError("SDO写入超时 NodeId=0x{NodeId:X2} Index=0x{Index:X4} SubIndex=0x{SubIndex:X2}",
                    nodeId, address.Index, address.SubIndex);
                tcs.TrySetResult(SdoResult.Fail(SdoAbortCode.SdoProtocolTimedOut));
            });

            _bus.Send(BuildWriteRequest(nodeId, address, data));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            sem.Release();
        }
    }

    private SemaphoreSlim GetNodeLock(byte nodeId)
        => _nodeLocks.GetOrAdd(nodeId, _ => new SemaphoreSlim(1, 1));

    private CanFrame BuildReadRequest(byte nodeId, OdAddress addr)
    {
        byte[] data = new byte[8];
        data[0] = CmdInitiateUpload;
        data[1] = (byte)(addr.Index & 0xFF);
        data[2] = (byte)(addr.Index >> 8);
        data[3] = addr.SubIndex;
        return new CanFrame(0x600u + nodeId, data);
    }

    private CanFrame BuildWriteRequest(byte nodeId, OdAddress addr, byte[] value)
    {
        byte[] data = new byte[8];
        int n = 4 - value.Length;
        data[0] = (byte)(0x23 | (n << 2));
        data[1] = (byte)(addr.Index & 0xFF);
        data[2] = (byte)(addr.Index >> 8);
        data[3] = addr.SubIndex;
        Array.Copy(value, 0, data, 4, value.Length);
        return new CanFrame(0x600u + nodeId, data);
    }

    private static void HandleReadResponse(CanFrame frame, OdAddress addr,
        TaskCompletionSource<SdoResult> tcs)
    {
        if (frame.Data.Length < 8) return;
        byte cmd = frame.Data[0];

        if ((cmd & 0x80) == 0x80)
        {
            uint abortCode = BitConverter.ToUInt32(frame.Data, 4);
            tcs.TrySetResult(SdoResult.Fail((SdoAbortCode)abortCode));
            return;
        }

        if ((cmd & 0xE0) == 0x40)
        {
            bool expedited    = (cmd & 0x02) != 0;
            bool sizeIndicated = (cmd & 0x01) != 0;
            if (!expedited) { tcs.TrySetResult(SdoResult.Fail(SdoAbortCode.GeneralError)); return; }

            int n = sizeIndicated ? (cmd >> 2) & 0x03 : 0;
            int len = 4 - n;
            byte[] result = new byte[len];
            Array.Copy(frame.Data, 4, result, 0, len);
            tcs.TrySetResult(SdoResult.Ok(result));
        }
    }

    private static void HandleWriteResponse(CanFrame frame, OdAddress addr,
        TaskCompletionSource<SdoResult> tcs)
    {
        if (frame.Data.Length < 8) return;
        byte cmd = frame.Data[0];

        if ((cmd & 0x80) == 0x80)
        {
            uint abortCode = BitConverter.ToUInt32(frame.Data, 4);
            tcs.TrySetResult(SdoResult.Fail((SdoAbortCode)abortCode));
            return;
        }

        if ((cmd & 0xE0) == 0x60)
            tcs.TrySetResult(SdoResult.Ok([]));
    }
}
