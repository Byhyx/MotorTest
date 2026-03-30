using MotorTester.Core.Abstractions;

namespace MotorTester.Infrastructure.Modbus;

/// <summary>
/// Modbus 请求优先级队列,支持 High/Normal 两级优先级。
/// High 优先级请求(控制指令)优先于 Normal 优先级(监控读取)。
/// </summary>
internal sealed class ModbusRequestQueue
{
    private const int HighBurstLimit = 3;

    private readonly Queue<QueueItem> _highQueue = new();
    private readonly Queue<QueueItem> _normalQueue = new();
    private readonly object _lock = new();
    private bool _isProcessing;
    private int _consecutiveHigh;

    public async Task<IDisposable> EnqueueAsync(ModbusPriority priority, CancellationToken ct)
    {
        QueueItem? item = null;
        var grantedImmediately = false;

        lock (_lock)
        {
            if (!_isProcessing)
            {
                _isProcessing = true;
                grantedImmediately = true;
                _consecutiveHigh = priority == ModbusPriority.High ? 1 : 0;
            }
            else
            {
                item = new QueueItem();
                if (priority == ModbusPriority.High)
                    _highQueue.Enqueue(item);
                else
                    _normalQueue.Enqueue(item);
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
                var next = DequeueNextFair();
                if (next is null)
                {
                    _isProcessing = false;
                    _consecutiveHigh = 0;
                    break;
                }

                if (next.TryGrant())
                    break;
            }
        }
    }

    private QueueItem? DequeueNextFair()
    {
        while (true)
        {
            QueueItem? next = null;
            if (_highQueue.Count > 0 && (_normalQueue.Count == 0 || _consecutiveHigh < HighBurstLimit))
            {
                next = _highQueue.Dequeue();
                _consecutiveHigh++;
            }
            else if (_normalQueue.Count > 0)
            {
                next = _normalQueue.Dequeue();
                _consecutiveHigh = 0;
            }
            else if (_highQueue.Count > 0)
            {
                next = _highQueue.Dequeue();
                _consecutiveHigh++;
            }

            if (next is null)
                return null;

            if (!next.IsFinished)
                return next;
        }
    }

    private sealed class QueueItem
    {
        private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsFinished => _tcs.Task.IsCompleted;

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
