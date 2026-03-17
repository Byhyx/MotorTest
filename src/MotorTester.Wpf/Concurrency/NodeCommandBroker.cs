using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MotorTester.Wpf.Concurrency;

/// <summary>
/// Node-level lightweight task broker:
/// - Same node: at most 1 write task and 1 read task.
/// - Different nodes: independent.
/// </summary>
public sealed class NodeCommandBroker : INodeCommandBroker
{
    private readonly INodeExecutionPolicy _policy;
    private readonly ILogger<NodeCommandBroker> _logger;
    private readonly ConcurrentDictionary<byte, NodeLockState> _states = new();

    public NodeCommandBroker(INodeExecutionPolicy policy, ILogger<NodeCommandBroker> logger)
    {
        _policy = policy;
        _logger = logger;
    }

    public bool TryAcquire(byte nodeId, NodeTaskKind kind, string owner, out IDisposable? lease)
    {
        lease = null;
        var state = _states.GetOrAdd(nodeId, _ => new NodeLockState());

        lock (state.SyncRoot)
        {
            switch (kind)
            {
                case NodeTaskKind.Write:
                    if (state.WriteOwners.Count >= _policy.MaxWritesPerNode)
                    {
                        var busyOwner = state.WriteOwners.FirstOrDefault();
                        _logger.LogDebug("任务获取失败 NodeId=0x{NodeId:X2} Owner={Owner} Kind={Kind} BusyOwner={BusyOwner}",
                            nodeId, owner, kind, busyOwner);
                        return false;
                    }
                    state.WriteOwners.Add(owner);
                    lease = new Lease(this, nodeId, kind, owner);
                    _logger.LogDebug("任务获取成功 NodeId=0x{NodeId:X2} Owner={Owner} Kind={Kind}", nodeId, owner, kind);
                    return true;

                case NodeTaskKind.Read:
                    if (state.ReadOwners.Count >= _policy.MaxReadsPerNode)
                    {
                        var busyOwner = state.ReadOwners.FirstOrDefault();
                        _logger.LogDebug("任务获取失败 NodeId=0x{NodeId:X2} Owner={Owner} Kind={Kind} BusyOwner={BusyOwner}",
                            nodeId, owner, kind, busyOwner);
                        return false;
                    }
                    state.ReadOwners.Add(owner);
                    lease = new Lease(this, nodeId, kind, owner);
                    _logger.LogDebug("任务获取成功 NodeId=0x{NodeId:X2} Owner={Owner} Kind={Kind}", nodeId, owner, kind);
                    return true;

                default:
                    return false;
            }
        }
    }

    public string? GetOwner(byte nodeId, NodeTaskKind kind)
    {
        if (!_states.TryGetValue(nodeId, out var state))
            return null;

        lock (state.SyncRoot)
        {
            return kind switch
            {
                NodeTaskKind.Write => state.WriteOwners.FirstOrDefault(),
                NodeTaskKind.Read  => state.ReadOwners.FirstOrDefault(),
                _                  => null
            };
        }
    }

    public bool IsBusy(byte nodeId, NodeTaskKind kind)
    {
        if (!_states.TryGetValue(nodeId, out var state))
            return false;

        lock (state.SyncRoot)
        {
            return kind switch
            {
                NodeTaskKind.Write => state.WriteOwners.Count > 0,
                NodeTaskKind.Read  => state.ReadOwners.Count > 0,
                _                  => false
            };
        }
    }

    public void ForceReleaseAll(byte nodeId)
    {
        if (!_states.TryGetValue(nodeId, out var state))
            return;

        lock (state.SyncRoot)
        {
            _logger.LogInformation("强制释放所有任务 NodeId=0x{NodeId:X2}", nodeId);
            state.WriteOwners.Clear();
            state.ReadOwners.Clear();
        }
    }

    private void Release(byte nodeId, NodeTaskKind kind, string owner)
    {
        if (!_states.TryGetValue(nodeId, out var state))
            return;

        lock (state.SyncRoot)
        {
            if (kind == NodeTaskKind.Write)
                state.WriteOwners.Remove(owner);
            else
                state.ReadOwners.Remove(owner);

            _logger.LogDebug("任务释放 NodeId=0x{NodeId:X2} Owner={Owner} Kind={Kind}", nodeId, owner, kind);
        }
    }

    private sealed class NodeLockState
    {
        public object SyncRoot { get; } = new();
        public HashSet<string> WriteOwners { get; } = [];
        public HashSet<string> ReadOwners  { get; } = [];
    }

    private sealed class Lease : IDisposable
    {
        private readonly NodeCommandBroker _owner;
        private readonly byte _nodeId;
        private readonly NodeTaskKind _kind;
        private readonly string _taskOwner;
        private int _disposed;

        public Lease(NodeCommandBroker owner, byte nodeId, NodeTaskKind kind, string taskOwner)
        {
            _owner = owner;
            _nodeId = nodeId;
            _kind = kind;
            _taskOwner = taskOwner;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _owner.Release(_nodeId, _kind, _taskOwner);
        }
    }
}
