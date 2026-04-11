using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf.ViewModels;

/// <summary>
/// Node telemetry monitor backed by shared SDO snapshot store.
/// </summary>
public sealed class SdoRealtimeMonitor : IDisposable
{
    private readonly byte _nodeId;
    private readonly ISdoSnapshotStore _snapshotStore;
    private readonly ISdoTelemetryService _telemetryService;
    private readonly object _syncRoot = new();

    private IDisposable? _nodeLease;
    private bool _isRunning;

    public event Action<MotorRealtimeData>? DataUpdated;

    public bool IsRunning
    {
        get
        {
            lock (_syncRoot) return _isRunning;
        }
    }

    public SdoRealtimeMonitor(
        byte nodeId,
        ISdoSnapshotStore snapshotStore,
        ISdoTelemetryService telemetryService,
        int fastIntervalMs = 100,
        int slowIntervalMs = 1000)
    {
        _nodeId = nodeId;
        _snapshotStore = snapshotStore;
        _telemetryService = telemetryService;
    }

    public void Start()
    {
        if (_nodeId == 0)
            return;

        lock (_syncRoot)
        {
            if (_isRunning)
                return;
            _isRunning = true;
            _snapshotStore.SnapshotUpdated += OnSnapshotUpdated;
            _nodeLease = _telemetryService.RegisterNode(_nodeId, "SdoRealtimeMonitor");
        }

        if (_snapshotStore.TryGetLatest(_nodeId, out var snapshot))
            DataUpdated?.Invoke(snapshot.MotorData with { Timestamp = DateTime.Now });
    }

    public void Stop()
    {
        IDisposable? lease = null;
        lock (_syncRoot)
        {
            if (!_isRunning)
                return;

            _isRunning = false;
            _snapshotStore.SnapshotUpdated -= OnSnapshotUpdated;
            lease = _nodeLease;
            _nodeLease = null;
        }

        lease?.Dispose();
    }

    private void OnSnapshotUpdated(NodeSdoSnapshot snapshot)
    {
        if (!_isRunning || snapshot.NodeId != _nodeId)
            return;

        DataUpdated?.Invoke(snapshot.MotorData with { Timestamp = DateTime.Now });
    }

    public void Dispose() => Stop();
}
