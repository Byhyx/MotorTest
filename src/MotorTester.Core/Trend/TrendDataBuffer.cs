namespace MotorTester.Core.Trend;

/// <summary>单个采样点</summary>
public readonly record struct TrendPoint(DateTime Time, double Value);

/// <summary>单节点、单通道的时序缓冲，线程安全</summary>
public sealed class TrendDataBuffer
{
    private const int MaxPoints = 100_000;
    private readonly Dictionary<TrendChannel, Queue<TrendPoint>> _data = new();
    private readonly Lock _lock = new();

    public TrendDataBuffer()
    {
        foreach (TrendChannel ch in Enum.GetValues<TrendChannel>())
            _data[ch] = new Queue<TrendPoint>(1024);
    }

    public void Add(TrendChannel channel, DateTime time, double value)
    {
        lock (_lock)
        {
            var q = _data[channel];
            if (q.Count >= MaxPoints) q.Dequeue();
            q.Enqueue(new TrendPoint(time, value));
        }
    }

    /// <summary>获取通道全部数据的快照</summary>
    public TrendPoint[] GetSnapshot(TrendChannel channel)
    {
        lock (_lock)
            return [.. _data[channel]];
    }

    /// <summary>获取最近 n 个点的快照</summary>
    public TrendPoint[] GetRecentSnapshot(TrendChannel channel, int count)
    {
        lock (_lock)
        {
            var q = _data[channel];
            return q.Count <= count
                ? [.. q]
                : [.. q.Skip(q.Count - count)];
        }
    }

    /// <summary>获取最近 n 个点写入预分配数组，返回实际写入数量（零堆分配）</summary>
    public int GetRecentSnapshotInto(TrendChannel channel, int count, TrendPoint[] dest)
    {
        lock (_lock)
        {
            var q = _data[channel];
            int take = Math.Min(q.Count, count);
            int skip = q.Count - take;
            int i = 0;
            foreach (var p in q)
            {
                if (skip-- > 0) continue;
                dest[i++] = p;
            }
            return take;
        }
    }

    public int Count(TrendChannel channel)
    {
        lock (_lock) return _data[channel].Count;
    }

    public void Clear()
    {
        lock (_lock)
            foreach (var q in _data.Values) q.Clear();
    }
}
