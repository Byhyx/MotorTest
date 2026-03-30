using System.Collections.Concurrent;

namespace MotorTester.Core.Abstractions;

/// <summary>
/// 线程安全的扭矩传感器最新值缓存。
/// </summary>
public sealed class TorqueTelemetryCache : ITorqueTelemetryCache
{
    private readonly ConcurrentDictionary<byte, CacheItem> _latestBySlave = new();

    public void Update(byte slaveId, TorqueSensorReading reading, DateTime sampledAtUtc)
    {
        if (slaveId == 0)
            return;

        _latestBySlave[slaveId] = new CacheItem(reading, sampledAtUtc);
    }

    public bool TryGetLatest(byte slaveId, out TorqueSensorReading reading, out DateTime sampledAtUtc)
    {
        if (_latestBySlave.TryGetValue(slaveId, out var item))
        {
            reading = item.Reading;
            sampledAtUtc = item.SampledAtUtc;
            return true;
        }

        reading = default;
        sampledAtUtc = default;
        return false;
    }

    private readonly record struct CacheItem(TorqueSensorReading Reading, DateTime SampledAtUtc);
}

