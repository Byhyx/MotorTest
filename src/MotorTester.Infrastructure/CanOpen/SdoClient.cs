using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>
/// CANopen SDO client (expedited transfer only).
/// - Per node: strict serial execution with priority queue.
/// - Cross node: limited global parallelism to reduce bus congestion.
/// - Send pacing: optional global gap and same-node gap.
/// </summary>
public sealed class SdoClient : ISdoClient
{
    private readonly ICanBus _bus;
    private readonly ICanOpenRouter _router;
    private readonly int _timeoutMs;
    private readonly int _interFrameGapMs;
    private readonly int _sameNodeGapMs;
    private readonly int _writeBurstBeforeRead;
    private readonly ILogger<SdoClient>? _logger;
    private readonly ICanTrafficGate? _trafficGate;

    private readonly SemaphoreSlim _globalConcurrency;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<byte, NodeQueueState> _nodeQueues = new();
    private readonly ConcurrentDictionary<byte, DateTime> _nodeNextSendUtc = new();
    private DateTime _nextSendUtc = DateTime.MinValue;
    private long _sequence;

    private const byte CmdInitiateUpload = 0x40;

    public SdoClient(ICanBus bus, ICanOpenRouter router, int timeoutMs = 5000)
        : this(bus, router, logger: null, timeoutMs, maxConcurrentTransactions: 2, interFrameGapMs: 1, sameNodeGapMs: 10, writeBurstBeforeRead: 5, true, trafficGate: null)
    {
    }

    public SdoClient(
        ICanBus bus,
        ICanOpenRouter router,
        ILogger<SdoClient> logger,
        int timeoutMs = 5000,
        int maxConcurrentTransactions = 2,
        int interFrameGapMs = 1,
        int sameNodeGapMs = 10,
        int writeBurstBeforeRead = 5,
        ICanTrafficGate? trafficGate = null)
        : this(bus, router, (ILogger<SdoClient>?)logger, timeoutMs, maxConcurrentTransactions, interFrameGapMs, sameNodeGapMs, writeBurstBeforeRead, true, trafficGate)
    {
    }

    private SdoClient(
        ICanBus bus,
        ICanOpenRouter router,
        ILogger<SdoClient>? logger,
        int timeoutMs,
        int maxConcurrentTransactions,
        int interFrameGapMs,
        int sameNodeGapMs,
        int writeBurstBeforeRead,
        bool _,
        ICanTrafficGate? trafficGate)
    {
        _bus = bus;
        _router = router;
        _timeoutMs = Math.Clamp(timeoutMs, 100, 30000);
        _interFrameGapMs = Math.Clamp(interFrameGapMs, 0, 100);
        _sameNodeGapMs = Math.Clamp(sameNodeGapMs, 0, 1000);
        _writeBurstBeforeRead = Math.Clamp(writeBurstBeforeRead, 1, 1000);
        _logger = logger;
        _trafficGate = trafficGate;
        _globalConcurrency = new SemaphoreSlim(Math.Clamp(maxConcurrentTransactions, 1, 32), Math.Clamp(maxConcurrentTransactions, 1, 32));
    }

    public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default)
        => ReadAsync(nodeId, address, SdoRequestOptions.Default, ct);

    public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct = default)
        => EnqueueAsync(nodeId, options, isWrite: false, token => ExecuteReadAsync(nodeId, address, options, token), ct);

    public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default)
        => WriteAsync(nodeId, address, data, SdoRequestOptions.Default, ct);

    public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct = default)
    {
        if (data.Length > 4)
            throw new ArgumentException("Expedited SDO supports up to 4 bytes.", nameof(data));

        return EnqueueAsync(nodeId, options, isWrite: true, token => ExecuteWriteAsync(nodeId, address, data, options, token), ct);
    }

    private Task<SdoResult> EnqueueAsync(
        byte nodeId,
        SdoRequestOptions options,
        bool isWrite,
        Func<CancellationToken, Task<SdoResult>> executor,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<SdoResult>(ct);

        var state = _nodeQueues.GetOrAdd(nodeId, _ => new NodeQueueState());
        var request = new PendingRequest(
            sequence: Interlocked.Increment(ref _sequence),
            options,
            DateTime.UtcNow,
            isWrite,
            ct,
            executor);

        lock (state.SyncRoot)
        {
            state.Queue.Add(request);
            if (!state.IsRunning)
            {
                state.IsRunning = true;
                _ = Task.Run(() => ProcessQueueAsync(nodeId, state));
            }
        }

        if (ct.CanBeCanceled)
            request.RegisterCancellation(() => TryCancelPendingRequest(state, request, ct));

        return request.Completion.Task;
    }

    private static void TryCancelPendingRequest(NodeQueueState state, PendingRequest request, CancellationToken ct)
    {
        bool removed = false;
        lock (state.SyncRoot)
        {
            removed = state.Queue.Remove(request);
        }

        if (removed)
            request.TrySetCanceled(ct);
    }

    private async Task ProcessQueueAsync(byte nodeId, NodeQueueState state)
    {
        while (true)
        {
            PendingRequest? request;
            lock (state.SyncRoot)
            {
                request = TakeNextRequestNoLock(state, _writeBurstBeforeRead);
                if (request is null)
                {
                    state.IsRunning = false;
                    state.ConsecutiveWrites = 0;
                    return;
                }
            }

            request.DisposeCancellationRegistration();

            if (_trafficGate?.IsPaused == true && !IsFirmwarePriority(request.Options))
            {
                request.TrySetResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
                continue;
            }

            if (request.Options.MaxQueueDelayMs > 0 &&
                (DateTime.UtcNow - request.EnqueueUtc).TotalMilliseconds > request.Options.MaxQueueDelayMs)
            {
                request.TrySetResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
                continue;
            }

            try
            {
                var result = await request.Executor(request.CancellationToken).ConfigureAwait(false);
                request.TrySetResult(result);
            }
            catch (OperationCanceledException) when (request.CancellationToken.IsCancellationRequested)
            {
                request.TrySetCanceled(request.CancellationToken);
            }
            catch (TrafficPausedException)
            {
                request.TrySetResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex,
                    "SDO queued request failed. NodeId=0x{NodeId:X2} Priority={Priority} Owner={Owner}",
                    nodeId, request.Options.Priority, request.Options.Owner ?? "-");
                request.TrySetResult(SdoResult.Fail(SdoAbortCode.GeneralError));
            }
        }
    }

    private static PendingRequest? TakeNextRequestNoLock(NodeQueueState state, int writeBurstBeforeRead)
    {
        var queue = state.Queue;
        if (queue.Count == 0) return null;

        int bestRead = -1;
        int bestWrite = -1;
        for (int i = 0; i < queue.Count; i++)
        {
            var candidate = queue[i];
            if (candidate.IsWrite)
            {
                if (bestWrite < 0 || IsHigherPriority(candidate, queue[bestWrite]))
                    bestWrite = i;
            }
            else
            {
                if (bestRead < 0 || IsHigherPriority(candidate, queue[bestRead]))
                    bestRead = i;
            }
        }

        if (bestRead < 0 && bestWrite < 0)
            return null;

        int selected;
        if (bestWrite < 0)
        {
            selected = bestRead;
            state.ConsecutiveWrites = 0;
        }
        else if (bestRead < 0)
        {
            selected = bestWrite;
            state.ConsecutiveWrites++;
        }
        else if (state.ConsecutiveWrites >= writeBurstBeforeRead)
        {
            selected = bestRead;
            state.ConsecutiveWrites = 0;
        }
        else
        {
            selected = bestWrite;
            state.ConsecutiveWrites++;
        }

        var request = queue[selected];
        queue.RemoveAt(selected);
        return request;
    }

    private static bool IsHigherPriority(PendingRequest left, PendingRequest right)
    {
        if (left.Options.Priority != right.Options.Priority)
            return left.Options.Priority < right.Options.Priority;
        return left.Sequence < right.Sequence;
    }

    private async Task<SdoResult> ExecuteReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct)
    {
        await _globalConcurrency.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<SdoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint responseCobId = 0x580u + nodeId;

            using var sub = _router.Subscribe(responseCobId, frame => HandleReadResponse(frame, tcs));
            await SendWithPacingAsync(nodeId, BuildReadRequest(nodeId, address), options, ct).ConfigureAwait(false);
            return await WaitResponseAsync(nodeId, address, tcs, ct).ConfigureAwait(false);
        }
        finally
        {
            _globalConcurrency.Release();
        }
    }

    private async Task<SdoResult> ExecuteWriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct)
    {
        await _globalConcurrency.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<SdoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            uint responseCobId = 0x580u + nodeId;

            using var sub = _router.Subscribe(responseCobId, frame => HandleWriteResponse(frame, tcs));
            await SendWithPacingAsync(nodeId, BuildWriteRequest(nodeId, address, data), options, ct).ConfigureAwait(false);
            return await WaitResponseAsync(nodeId, address, tcs, ct).ConfigureAwait(false);
        }
        finally
        {
            _globalConcurrency.Release();
        }
    }

    private async Task<SdoResult> WaitResponseAsync(
        byte nodeId,
        OdAddress address,
        TaskCompletionSource<SdoResult> tcs,
        CancellationToken externalCt)
    {
        using var timeoutCts = new CancellationTokenSource(_timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt, timeoutCts.Token);

        try
        {
            return await tcs.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !externalCt.IsCancellationRequested)
        {
            _logger?.LogError(
                "SDO timeout. NodeId=0x{NodeId:X2} Index=0x{Index:X4} SubIndex=0x{SubIndex:X2}",
                nodeId, address.Index, address.SubIndex);
            return SdoResult.Fail(SdoAbortCode.SdoProtocolTimedOut);
        }
    }

    private async Task SendWithPacingAsync(byte nodeId, CanFrame frame, SdoRequestOptions options, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_interFrameGapMs > 0 || _sameNodeGapMs > 0)
            {
                var now = DateTime.UtcNow;
                var scheduledUtc = now;

                if (_interFrameGapMs > 0 && _nextSendUtc > scheduledUtc)
                    scheduledUtc = _nextSendUtc;

                if (_sameNodeGapMs > 0 &&
                    _nodeNextSendUtc.TryGetValue(nodeId, out var nodeNextUtc) &&
                    nodeNextUtc > scheduledUtc)
                {
                    scheduledUtc = nodeNextUtc;
                }

                var delay = scheduledUtc - now;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct).ConfigureAwait(false);
            }

            if (_trafficGate?.IsPaused == true && !IsFirmwarePriority(options))
                throw new TrafficPausedException();

            _bus.Send(frame);

            if (_interFrameGapMs > 0)
                _nextSendUtc = DateTime.UtcNow.AddMilliseconds(_interFrameGapMs);
            if (_sameNodeGapMs > 0)
                _nodeNextSendUtc[nodeId] = DateTime.UtcNow.AddMilliseconds(_sameNodeGapMs);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private static bool IsFirmwarePriority(SdoRequestOptions options)
        => options.Owner is not null
           && options.Owner.StartsWith("Firmware.", StringComparison.Ordinal);

    private sealed class TrafficPausedException : Exception
    {
    }

    private static CanFrame BuildReadRequest(byte nodeId, OdAddress addr)
    {
        byte[] data = new byte[8];
        data[0] = CmdInitiateUpload;
        data[1] = (byte)(addr.Index & 0xFF);
        data[2] = (byte)(addr.Index >> 8);
        data[3] = addr.SubIndex;
        return new CanFrame(0x600u + nodeId, data);
    }

    private static CanFrame BuildWriteRequest(byte nodeId, OdAddress addr, byte[] value)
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

    private static void HandleReadResponse(CanFrame frame, TaskCompletionSource<SdoResult> tcs)
    {
        if (frame.DataLength < 8) return;
        byte cmd = frame.GetByte(0);

        Span<byte> payload = stackalloc byte[8];
        frame.CopyTo(payload);

        if ((cmd & 0x80) == 0x80)
        {
            uint abortCode = BitConverter.ToUInt32(payload[4..8]);
            tcs.TrySetResult(SdoResult.Fail((SdoAbortCode)abortCode));
            return;
        }

        if ((cmd & 0xE0) != 0x40) return;

        bool expedited = (cmd & 0x02) != 0;
        bool sizeIndicated = (cmd & 0x01) != 0;
        if (!expedited)
        {
            tcs.TrySetResult(SdoResult.Fail(SdoAbortCode.GeneralError));
            return;
        }

        int n = sizeIndicated ? (cmd >> 2) & 0x03 : 0;
        int len = 4 - n;
        byte[] result = new byte[len];
        payload.Slice(4, len).CopyTo(result);
        tcs.TrySetResult(SdoResult.Ok(result));
    }

    private static void HandleWriteResponse(CanFrame frame, TaskCompletionSource<SdoResult> tcs)
    {
        if (frame.DataLength < 8) return;
        byte cmd = frame.GetByte(0);

        if ((cmd & 0x80) == 0x80)
        {
            Span<byte> payload = stackalloc byte[8];
            frame.CopyTo(payload);
            uint abortCode = BitConverter.ToUInt32(payload[4..8]);
            tcs.TrySetResult(SdoResult.Fail((SdoAbortCode)abortCode));
            return;
        }

        if ((cmd & 0xE0) == 0x60)
            tcs.TrySetResult(SdoResult.Ok(Array.Empty<byte>()));
    }

    private sealed class NodeQueueState
    {
        public object SyncRoot { get; } = new();
        public List<PendingRequest> Queue { get; } = [];
        public bool IsRunning { get; set; }
        public int ConsecutiveWrites { get; set; }
    }

    private sealed class PendingRequest
    {
        private CancellationTokenRegistration _cancellationRegistration;

        public long Sequence { get; }
        public SdoRequestOptions Options { get; }
        public DateTime EnqueueUtc { get; }
        public bool IsWrite { get; }
        public CancellationToken CancellationToken { get; }
        public Func<CancellationToken, Task<SdoResult>> Executor { get; }
        public TaskCompletionSource<SdoResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PendingRequest(
            long sequence,
            SdoRequestOptions options,
            DateTime enqueueUtc,
            bool isWrite,
            CancellationToken cancellationToken,
            Func<CancellationToken, Task<SdoResult>> executor)
        {
            Sequence = sequence;
            Options = options;
            EnqueueUtc = enqueueUtc;
            IsWrite = isWrite;
            CancellationToken = cancellationToken;
            Executor = executor;
        }

        public void RegisterCancellation(Action callback)
            => _cancellationRegistration = CancellationToken.Register(callback);

        public void DisposeCancellationRegistration()
            => _cancellationRegistration.Dispose();

        public void TrySetResult(SdoResult result)
            => Completion.TrySetResult(result);

        public void TrySetCanceled(CancellationToken ct)
            => Completion.TrySetCanceled(ct);
    }
}
