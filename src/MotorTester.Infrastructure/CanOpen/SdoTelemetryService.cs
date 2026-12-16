using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Infrastructure.CanOpen;

public sealed class SdoTelemetryService : ISdoTelemetryService, ISdoSnapshotStore, IDisposable
{
    private static readonly SdoRequestOptions FastReadOptions =
        new(Priority: SdoPriority.Low, MaxQueueDelayMs: 200, Owner: "SdoTelemetry.Fast");

    private static readonly SdoRequestOptions SlowReadOptions =
        new(Priority: SdoPriority.Background, MaxQueueDelayMs: 500, Owner: "SdoTelemetry.Slow");

    private readonly ISdoClient _sdo;
    private readonly ILogger<SdoTelemetryService> _logger;
    private readonly ICanTrafficGate? _trafficGate;
    private readonly int _fastIntervalMs;
    private readonly int _slowIntervalMs;
    private readonly int _staleAfterMs;
    private readonly IReadOnlyList<OdAddress> _fastAddresses;
    private readonly IReadOnlyList<OdAddress> _slowAddresses;

    private readonly ConcurrentDictionary<byte, NodeState> _nodes = new();
    private readonly ConcurrentDictionary<byte, NodeSdoSnapshot> _latestSnapshots = new();

    public event Action<NodeSdoSnapshot>? SnapshotUpdated;

    public SdoTelemetryService(
        ISdoClient sdo,
        ISettingsService settings,
        ILogger<SdoTelemetryService> logger,
        ICanTrafficGate? trafficGate = null)
    {
        _sdo = sdo;
        _logger = logger;
        _trafficGate = trafficGate;

        var cfg = settings.Current.SdoTelemetry;
        _fastIntervalMs = Math.Clamp(cfg.FastIntervalMs, 20, 5000);
        _slowIntervalMs = Math.Clamp(cfg.SlowIntervalMs, _fastIntervalMs, 20000);
        _staleAfterMs = Math.Clamp(cfg.StaleAfterMs, 200, 60000);

        _fastAddresses = NormalizeAddresses(cfg.FastAddresses, []);
        _slowAddresses = NormalizeAddresses(cfg.SlowAddresses, _fastAddresses);
    }

    public IDisposable RegisterNode(byte nodeId, string owner)
    {
        if (nodeId is 0 or > 127)
        {
            _logger.LogWarning(
                "Ignore SDO telemetry register request for invalid node id. NodeId=0x{NodeId:X2} Owner={Owner}",
                nodeId,
                owner);
            return NoopLease.Instance;
        }

        var state = _nodes.GetOrAdd(nodeId, static _ => new NodeState());
        lock (state.SyncRoot)
        {
            state.RefCount++;
            if (state.RefCount == 1)
            {
                state.Cts = new CancellationTokenSource();
                state.LoopTask = Task.Run(() => RunNodeLoopAsync(nodeId, state, state.Cts.Token));
            }
        }

        return new Lease(this, nodeId, owner);
    }

    public bool TryGetLatest(byte nodeId, out NodeSdoSnapshot snapshot)
        => _latestSnapshots.TryGetValue(nodeId, out snapshot!);

    private async Task RunNodeLoopAsync(byte nodeId, NodeState state, CancellationToken ct)
    {
        using var fastTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(_fastIntervalMs));
        DateTime nextSlowAtUtc = DateTime.UtcNow;

        try
        {
            nextSlowAtUtc = await PollCycleAsync(nodeId, state, nextSlowAtUtc, ct).ConfigureAwait(false);

            while (await fastTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                nextSlowAtUtc = await PollCycleAsync(nodeId, state, nextSlowAtUtc, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SDO telemetry loop crashed. NodeId=0x{NodeId:X2}", nodeId);
        }
    }

    private async Task<DateTime> PollCycleAsync(byte nodeId, NodeState state, DateTime nextSlowAtUtc, CancellationToken ct)
    {
        await PollAddressGroupAsync(nodeId, state, _fastAddresses, FastReadOptions, ct).ConfigureAwait(false);

        if (DateTime.UtcNow >= nextSlowAtUtc)
        {
            await PollAddressGroupAsync(nodeId, state, _slowAddresses, SlowReadOptions, ct).ConfigureAwait(false);
            nextSlowAtUtc = DateTime.UtcNow.AddMilliseconds(_slowIntervalMs);
        }

        PublishSnapshot(nodeId, state);
        return nextSlowAtUtc;
    }

    private async Task PollAddressGroupAsync(
        byte nodeId,
        NodeState state,
        IReadOnlyList<OdAddress> addresses,
        SdoRequestOptions options,
        CancellationToken ct)
    {
        for (int i = 0; i < addresses.Count; i++)
        {
            while (_trafficGate?.IsPaused == true)
                await Task.Delay(50, ct).ConfigureAwait(false);

            var address = addresses[i];
            var result = await _sdo.ReadAsync(nodeId, address, options, ct).ConfigureAwait(false);
            if (!result.Success || result.Data is null || result.Data.Length == 0)
                continue;

            lock (state.SyncRoot)
            {
                if (!state.Fields.TryGetValue(address, out var field))
                {
                    field = new FieldState();
                    state.Fields[address] = field;
                }

                if (!SequenceEqual(field.Data, result.Data))
                {
                    field.Data = (byte[])result.Data.Clone();
                    field.SnapshotBytes = null;
                }
                field.SampledAtUtc = DateTime.UtcNow;
                field.HasValue = true;

                state.LastData = ApplyDecodedValue(state.LastData, address, field.Data!);
            }
        }
    }

    private void PublishSnapshot(byte nodeId, NodeState state)
    {
        NodeSdoSnapshot? snapshot = null;
        lock (state.SyncRoot)
        {
            if (state.Fields.Count == 0)
                return;

            DateTime nowUtc = DateTime.UtcNow;
            var staleThreshold = TimeSpan.FromMilliseconds(_staleAfterMs);
            var fields = new Dictionary<OdAddress, SdoFieldSnapshot>(state.Fields.Count);

            foreach (var pair in state.Fields)
            {
                var field = pair.Value;
                var quality = SdoFieldQuality.Invalid;
                if (field.HasValue)
                {
                    quality = nowUtc - field.SampledAtUtc > staleThreshold
                        ? SdoFieldQuality.Stale
                        : SdoFieldQuality.Fresh;
                }

                if (field.HasValue && field.Data is not null)
                    field.SnapshotBytes ??= (byte[])field.Data.Clone();

                fields[pair.Key] = new SdoFieldSnapshot(
                    pair.Key,
                    field.SnapshotBytes ?? [],
                    field.SampledAtUtc,
                    quality);
            }

            snapshot = new NodeSdoSnapshot
            {
                NodeId = nodeId,
                UpdatedAtUtc = nowUtc,
                MotorData = state.LastData with { Timestamp = DateTime.Now },
                Fields = fields
            };
        }

        if (snapshot is null)
            return;

        _latestSnapshots[nodeId] = snapshot;
        SnapshotUpdated?.Invoke(snapshot);
    }

    private static bool SequenceEqual(byte[]? left, byte[] right)
    {
        if (left is null || left.Length != right.Length) return false;
        for (var i = 0; i < right.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
    }

    private static MotorRealtimeData ApplyDecodedValue(MotorRealtimeData current, OdAddress address, byte[] data)
    {
        return (address.Index, address.SubIndex) switch
        {
            (0x3000, 0x00) when data.Length >= 2 => current with { ActualVelocity = BitConverter.ToInt16(data, 0) },
            (0x3001, 0x00) when data.Length >= 4 => current with { AbsolutePosition = BitConverter.ToInt32(data, 0) },
            (0x3004, 0x00) when data.Length >= 2 => current with { ActualTorque = BitConverter.ToInt16(data, 0) },
            (0x3005, 0x00) when data.Length >= 2 => current with { ActualCurrent = BitConverter.ToInt16(data, 0) },
            (0x3009, 0x00) when data.Length >= 2 => current with { BusVoltage = BitConverter.ToUInt16(data, 0) },
            (0x300A, 0x00) when data.Length >= 4 => current with { AlarmCode = BitConverter.ToUInt32(data, 0) },
            (0x300D, 0x00) when data.Length >= 2 => current with { CoilTemperature = BitConverter.ToUInt16(data, 0) },
            (0x300E, 0x00) when data.Length >= 2 => current with { ModuleTemperature = BitConverter.ToUInt16(data, 0) },
            (0x300F, 0x00) when data.Length >= 4 => current with { Encoder2Position = BitConverter.ToUInt32(data, 0) },
            (0x6061, 0x00) when data.Length >= 1 => current with { ActualMode = data[0] },
            (0x6064, 0x00) when data.Length >= 4 => current with { UserPosition = BitConverter.ToInt32(data, 0) },
            (0x3008, 0x00) when data.Length >= 4 => current with { InternalEncoder = BitConverter.ToInt32(data, 0) },
            (0x6041, 0x00) when data.Length >= 2 => DecodeStatusWord(current, BitConverter.ToUInt16(data, 0)),
            _ => current
        };
    }

    private static MotorRealtimeData DecodeStatusWord(MotorRealtimeData current, ushort statusWord)
        => current with
        {
            StatusWord = statusWord,
            State = Cia402StatusWord.Decode(statusWord)
        };

    private static IReadOnlyList<OdAddress> NormalizeAddresses(IEnumerable<string> rawAddresses, IEnumerable<OdAddress> excludes)
    {
        var excluded = new HashSet<OdAddress>(excludes);
        var result = new List<OdAddress>();
        var dedupe = new HashSet<OdAddress>();

        foreach (var item in rawAddresses)
        {
            if (!TryParseAddress(item, out var address))
                continue;
            if (excluded.Contains(address))
                continue;
            if (!dedupe.Add(address))
                continue;
            result.Add(address);
        }

        return result;
    }

    private static bool TryParseAddress(string text, out OdAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim().Replace("/", ":");
        var parts = normalized.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
            return false;

        if (!TryParseHexOrDec(parts[0], out var index) || index > ushort.MaxValue)
            return false;

        byte subIndex = 0;
        if (parts.Length == 2)
        {
            if (!TryParseHexOrDec(parts[1], out var sub) || sub > byte.MaxValue)
                return false;
            subIndex = (byte)sub;
        }

        address = new OdAddress((ushort)index, subIndex);
        return true;
    }

    private static bool TryParseHexOrDec(string text, out uint value)
    {
        value = 0;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        if (uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out value))
            return true;
        return uint.TryParse(s, out value);
    }

    private void ReleaseNode(byte nodeId)
    {
        if (!_nodes.TryGetValue(nodeId, out var state))
            return;

        CancellationTokenSource? ctsToCancel = null;
        lock (state.SyncRoot)
        {
            if (state.RefCount > 0)
                state.RefCount--;

            if (state.RefCount == 0)
            {
                ctsToCancel = state.Cts;
                state.Cts = null;
            }
        }

        ctsToCancel?.Cancel();
        if (ctsToCancel is not null)
            _nodes.TryRemove(nodeId, out _);
    }

    public void Dispose()
    {
        var states = _nodes.ToArray();
        foreach (var pair in states)
        {
            lock (pair.Value.SyncRoot)
            {
                pair.Value.Cts?.Cancel();
                pair.Value.Cts = null;
                pair.Value.RefCount = 0;
            }
        }
        _nodes.Clear();
    }

    private sealed class FieldState
    {
        public byte[]? Data { get; set; }
        public byte[]? SnapshotBytes { get; set; }
        public DateTime SampledAtUtc { get; set; }
        public bool HasValue { get; set; }
    }

    private sealed class NodeState
    {
        public object SyncRoot { get; } = new();
        public int RefCount { get; set; }
        public CancellationTokenSource? Cts { get; set; }
        public Task LoopTask { get; set; } = Task.CompletedTask;
        public Dictionary<OdAddress, FieldState> Fields { get; } = [];
        public MotorRealtimeData LastData { get; set; } = MotorRealtimeData.Empty;
    }

    private sealed class Lease : IDisposable
    {
        private readonly SdoTelemetryService _owner;
        private readonly byte _nodeId;
        private readonly string _requestOwner;
        private int _disposed;

        public Lease(SdoTelemetryService owner, byte nodeId, string requestOwner)
        {
            _owner = owner;
            _nodeId = nodeId;
            _requestOwner = requestOwner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _owner._logger.LogDebug("Release SDO telemetry lease. NodeId=0x{NodeId:X2} Owner={Owner}", _nodeId, _requestOwner);
            _owner.ReleaseNode(_nodeId);
        }
    }

    private sealed class NoopLease : IDisposable
    {
        public static readonly NoopLease Instance = new();
        public void Dispose()
        {
        }
    }
}
