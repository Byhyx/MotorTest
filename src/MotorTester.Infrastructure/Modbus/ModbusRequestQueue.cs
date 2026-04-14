using MotorTester.Core.Abstractions;

namespace MotorTester.Infrastructure.Modbus;

/// <summary>
/// Modbus 请求优先级队列。
/// - 支持 High/Normal 两级优先级。
/// - 同优先级下按“写优先读”，并在写达到阈值后插入一次读（默认写5读1）。
/// </summary>
internal sealed class ModbusRequestQueue
{
    private readonly List<QueueItem> _queue = [];
    private readonly object _lock = new();
    private readonly int _writeBurstBeforeRead;
    private bool _isProcessing;
    private int _consecutiveWrites;
    private long _sequence;

    public ModbusRequestQueue(int writeBurstBeforeRead)
    {
        _writeBurstBeforeRead = Math.Clamp(writeBurstBeforeRead, 1, 1000);
    }

    public async Task<IDisposable> EnqueueAsync(ModbusPriority priority, bool isWrite, CancellationToken ct)
    {
        QueueItem? item = null;
        var grantedImmediately = false;

        lock (_lock)
        {
            if (!_isProcessing)
            {
                _isProcessing = true;
                grantedImmediately = true;
                _consecutiveWrites = isWrite ? 1 : 0;
            }
            else
            {
                item = new QueueItem(priority, isWrite, Interlocked.Increment(ref _sequence));
                _queue.Add(item);
            }
        }

        if (!grantedImmediately && item is not null)
        {
            using (ct.Register(() => item.TryCancel(ct)))
            {
                await item.WaitAsync();
            }
        }

        return new ReleaseToken(this);
    }

    private void Release()
    {
        lock (_lock)
        {
            while (true)
            {
                var next = TakeNextNoLock();
                if (next is null)
                {
                    _isProcessing = false;
                    _consecutiveWrites = 0;
                    break;
                }

                if (next.TryGrant())
                    break;
            }
        }
    }

    private QueueItem? TakeNextNoLock()
    {
        for (int i = _queue.Count - 1; i >= 0; i--)
        {
            if (_queue[i].IsFinished)
                _queue.RemoveAt(i);
        }

        if (_queue.Count == 0)
            return null;

        var activePriority = ModbusPriority.Normal;
        var activePriorityRank = int.MaxValue;
        for (int i = 0; i < _queue.Count; i++)
        {
            var item = _queue[i];
            if (item.IsFinished)
                continue;

            var rank = PriorityRank(item.Priority);
            if (rank < activePriorityRank)
            {
                activePriorityRank = rank;
                activePriority = item.Priority;
            }
        }
        var selected = SelectIndexNoLock(activePriority);
        if (selected < 0)
            return null;

        var request = _queue[selected];
        _queue.RemoveAt(selected);

        if (request.IsWrite)
            _consecutiveWrites++;
        else
            _consecutiveWrites = 0;

        return request;
    }

    private int SelectIndexNoLock(ModbusPriority activePriority)
    {
        int bestWrite = -1;
        int bestRead = -1;

        for (int i = 0; i < _queue.Count; i++)
        {
            var candidate = _queue[i];
            if (candidate.IsFinished || candidate.Priority != activePriority)
                continue;

            if (candidate.IsWrite)
            {
                if (bestWrite < 0 || candidate.Sequence < _queue[bestWrite].Sequence)
                    bestWrite = i;
            }
            else
            {
                if (bestRead < 0 || candidate.Sequence < _queue[bestRead].Sequence)
                    bestRead = i;
            }
        }

        if (bestWrite < 0)
            return bestRead;

        if (bestRead < 0)
            return bestWrite;

        return _consecutiveWrites >= _writeBurstBeforeRead
            ? bestRead
            : bestWrite;
    }

    private static int PriorityRank(ModbusPriority priority)
        => priority == ModbusPriority.High ? 0 : 1;

    private sealed class QueueItem
    {
        private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ModbusPriority Priority { get; }
        public bool IsWrite { get; }
        public long Sequence { get; }
        public bool IsFinished => _tcs.Task.IsCompleted;

        public QueueItem(ModbusPriority priority, bool isWrite, long sequence)
        {
            Priority = priority;
            IsWrite = isWrite;
            Sequence = sequence;
        }

        public Task WaitAsync()
        {
            return _tcs.Task;
        }

        public bool TryGrant()
        {
            return _tcs.TrySetResult();
        }

        public void TryCancel(CancellationToken ct)
        {
            _tcs.TrySetCanceled(ct);
        }
    }

    private sealed class ReleaseToken : IDisposable
    {
        private readonly ModbusRequestQueue _queue;
        private int _disposed;

        public ReleaseToken(ModbusRequestQueue queue) => _queue = queue;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _queue.Release();
        }
    }
}
