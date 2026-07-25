using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

public readonly record struct TrendPoint(DateTime Time, double Value);

internal sealed class RingBuffer
{
    private readonly TrendPoint[] _buf;
    private int _head;
    private int _count;

    public int Count => _count;

    public RingBuffer(int capacity) => _buf = new TrendPoint[capacity];

    public void Add(TrendPoint p)
    {
        if (_count < _buf.Length)
        {
            _buf[(_head + _count) % _buf.Length] = p;
            _count++;
            return;
        }

        _buf[_head] = p;
        _head = (_head + 1) % _buf.Length;
    }

    public int CopyRecentInto(TrendPoint[] dest, int take)
    {
        take = Math.Min(take, _count);
        if (take <= 0) return 0;

        int start = (_head + _count - take + _buf.Length) % _buf.Length;
        CopyFrom(start, take, dest, 0);
        return take;
    }

    /// <summary>Copy points with Time &gt; since (exclusive), chronologically into dest. Returns count copied.</summary>
    public int CopyNewerThan(DateTime since, TrendPoint[] dest)
    {
        if (_count == 0) return 0;

        int oldestIdx = (_head - _count + _buf.Length) % _buf.Length;
        int firstIdx = -1;
        for (int i = 0; i < _count; i++)
        {
            int idx = (oldestIdx + i) % _buf.Length;
            if (_buf[idx].Time > since)
            {
                firstIdx = idx;
                break;
            }
        }

        if (firstIdx < 0) return 0;

        int remaining = _count;
        // Skip points up to firstIdx from oldest
        int skipped = (firstIdx - oldestIdx + _buf.Length) % _buf.Length;
        int count = remaining - skipped;
        if (count <= 0) return 0;

        CopyFrom(firstIdx, count, dest, 0);
        return count;
    }

    private void CopyFrom(int start, int count, TrendPoint[] dest, int destOffset)
    {
        int firstLen = Math.Min(count, _buf.Length - start);
        Array.Copy(_buf, start, dest, destOffset, firstLen);
        if (firstLen < count)
            Array.Copy(_buf, 0, dest, destOffset + firstLen, count - firstLen);
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }
}

public sealed class TrendDataBuffer
{
    private const int MaxPoints = 5000;
    private static readonly TrendChannel[] OrderedChannels = Enum.GetValues<TrendChannel>();

    private readonly Dictionary<TrendChannel, RingBuffer> _data = new();
    private readonly Lock _lock = new();

    public TrendDataBuffer()
    {
        foreach (TrendChannel ch in OrderedChannels)
            _data[ch] = new RingBuffer(MaxPoints);
    }

    public void AddBatch(DateTime time, MotorRealtimeData d)
    {
        lock (_lock)
        {
            _data[TrendChannel.Speed].Add(new TrendPoint(time, d.ActualVelocity));
            _data[TrendChannel.AbsPosition].Add(new TrendPoint(time, d.AbsolutePosition));
            _data[TrendChannel.Torque].Add(new TrendPoint(time, d.ActualTorque));
            _data[TrendChannel.Current].Add(new TrendPoint(time, d.ActualCurrent / 10.0));
            _data[TrendChannel.Voltage].Add(new TrendPoint(time, d.BusVoltage));
            _data[TrendChannel.CoilTemp].Add(new TrendPoint(time, d.CoilTemperature));
            _data[TrendChannel.ModuleTemp].Add(new TrendPoint(time, d.ModuleTemperature));
            _data[TrendChannel.Encoder2].Add(new TrendPoint(time, d.Encoder2Position));
            _data[TrendChannel.UserPosition].Add(new TrendPoint(time, d.UserPosition));
        }
    }

    public int GetRecentSnapshotInto(TrendChannel channel, int count, TrendPoint[] dest)
    {
        lock (_lock)
            return _data[channel].CopyRecentInto(dest, count);
    }

    public int GetNewerSnapshotInto(TrendChannel channel, DateTime since, TrendPoint[] dest)
    {
        lock (_lock)
            return _data[channel].CopyNewerThan(since, dest);
    }

    public int Count(TrendChannel channel)
    {
        lock (_lock)
            return _data[channel].Count;
    }

    public void Clear()
    {
        lock (_lock)
            foreach (var rb in _data.Values) rb.Clear();
    }
}
