using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

/// <summary>单个采样点</summary>
public readonly record struct TrendPoint(DateTime Time, double Value);

/// <summary>单通道环形缓冲，线程安全</summary>
internal sealed class RingBuffer
{
    private readonly TrendPoint[] _buf;
    private int _head;   // 最旧点的索引
    private int _count;

    public int Count  => _count;
    public int Capacity => _buf.Length;

    public RingBuffer(int capacity) => _buf = new TrendPoint[capacity];

    public void Add(TrendPoint p)
    {
        if (_count < _buf.Length)
        {
            _buf[(_head + _count) % _buf.Length] = p;
            _count++;
        }
        else
        {
            // 覆盖最旧点，head 前进
            _buf[_head] = p;
            _head = (_head + 1) % _buf.Length;
        }
    }

    /// <summary>将最近 take 个点复制到 dest[0..take-1]，返回实际复制数量</summary>
    public int CopyRecentInto(TrendPoint[] dest, int take)
    {
        take = Math.Min(take, _count);
        if (take == 0) return 0;

        // 最近 take 个点的起始索引
        int start = (_head + _count - take + _buf.Length) % _buf.Length;

        int firstLen = Math.Min(take, _buf.Length - start);
        Array.Copy(_buf, start, dest, 0, firstLen);
        if (firstLen < take)
            Array.Copy(_buf, 0, dest, firstLen, take - firstLen);

        return take;
    }

public void Clear() { _head = 0; _count = 0; }
}

/// <summary>单节点、多通道时序缓冲，线程安全</summary>
public sealed class TrendDataBuffer
{
    private const int MaxPoints = 6_000;
    private readonly Dictionary<TrendChannel, RingBuffer> _data = new();
    private readonly Lock _lock = new();

    public TrendDataBuffer()
    {
        foreach (TrendChannel ch in Enum.GetValues<TrendChannel>())
            _data[ch] = new RingBuffer(MaxPoints);
    }

    public void Add(TrendChannel channel, DateTime time, double value)
    {
        lock (_lock)
            _data[channel].Add(new TrendPoint(time, value));
    }

    /// <summary>一次锁写入全部9个通道，减少锁竞争</summary>
    public void AddBatch(DateTime time, MotorRealtimeData d)
    {
        lock (_lock)
        {
            _data[TrendChannel.Speed]       .Add(new TrendPoint(time, d.ActualVelocity));
            _data[TrendChannel.AbsPosition] .Add(new TrendPoint(time, d.AbsolutePosition));
            _data[TrendChannel.Torque]      .Add(new TrendPoint(time, d.ActualTorque));
            _data[TrendChannel.Current]     .Add(new TrendPoint(time, d.ActualCurrent / 10.0));
            _data[TrendChannel.Voltage]     .Add(new TrendPoint(time, d.BusVoltage));
            _data[TrendChannel.CoilTemp]    .Add(new TrendPoint(time, d.CoilTemperature));
            _data[TrendChannel.ModuleTemp]  .Add(new TrendPoint(time, d.ModuleTemperature));
            _data[TrendChannel.Encoder2]    .Add(new TrendPoint(time, d.Encoder2Position));
            _data[TrendChannel.UserPosition].Add(new TrendPoint(time, d.UserPosition));
        }
    }

    /// <summary>获取最近 n 个点写入预分配数组，返回实际写入数量（零堆分配）</summary>
    public int GetRecentSnapshotInto(TrendChannel channel, int count, TrendPoint[] dest)
    {
        lock (_lock)
            return _data[channel].CopyRecentInto(dest, count);
    }

    public int Count(TrendChannel channel)
    {
        lock (_lock) return _data[channel].Count;
    }

    public void Clear()
    {
        lock (_lock)
            foreach (var rb in _data.Values) rb.Clear();
    }
}
