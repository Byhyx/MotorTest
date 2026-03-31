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
        int firstLen = Math.Min(take, _buf.Length - start);

        Array.Copy(_buf, start, dest, 0, firstLen);
        if (firstLen < take)
            Array.Copy(_buf, 0, dest, firstLen, take - firstLen);

        return take;
    }

    public void Clear()
    {
        _head = 0;
        _count = 0;
    }
}

public sealed class TrendDataBuffer
{
    // 3x point mode (min/max/latest) needs a larger history budget.
    private const int MaxPoints = 18_000;
    private static readonly TrendChannel[] OrderedChannels = Enum.GetValues<TrendChannel>();

    private readonly Dictionary<TrendChannel, RingBuffer> _data = new();
    private readonly Lock _lock = new();

    public TrendDataBuffer()
    {
        foreach (TrendChannel ch in OrderedChannels)
            _data[ch] = new RingBuffer(MaxPoints);
    }

    public void Add(TrendChannel channel, DateTime time, double value)
    {
        lock (_lock)
            _data[channel].Add(new TrendPoint(time, value));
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

    // For each interval, store envelope (min/max) and latest value.
    public void AddBatchEnvelope(DateTime time, IReadOnlyList<double> minValues, IReadOnlyList<double> maxValues, IReadOnlyList<double> latestValues)
    {
        if (minValues.Count < OrderedChannels.Length || maxValues.Count < OrderedChannels.Length || latestValues.Count < OrderedChannels.Length)
            throw new ArgumentException("Envelope input length does not match channel count.");

        DateTime tMin = time.AddMilliseconds(-0.2);
        DateTime tMax = time.AddMilliseconds(-0.1);

        lock (_lock)
        {
            for (int i = 0; i < OrderedChannels.Length; i++)
            {
                double min = minValues[i];
                double max = maxValues[i];
                double latest = latestValues[i];
                var rb = _data[OrderedChannels[i]];

                if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(latest))
                    continue;

                if (Math.Abs(max - min) < 1e-9)
                {
                    rb.Add(new TrendPoint(time, latest));
                    continue;
                }

                rb.Add(new TrendPoint(tMin, min));
                rb.Add(new TrendPoint(tMax, max));
                rb.Add(new TrendPoint(time, latest));
            }
        }
    }

    public int GetRecentSnapshotInto(TrendChannel channel, int count, TrendPoint[] dest)
    {
        lock (_lock)
            return _data[channel].CopyRecentInto(dest, count);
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
