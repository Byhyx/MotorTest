using System.Diagnostics;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

/// <summary>
/// SDO 实时监控器：按节点轮询对象字典，输出 MotorRealtimeData 快照。
/// 策略：
/// - 快速字段 100ms
/// - 慢速字段 500ms
/// - 若节点写任务忙，则本周期跳过（写优先）
/// </summary>
public sealed class SdoRealtimeMonitor : IDisposable
{
    private readonly byte _nodeId;
    private readonly ISdoClient _sdo;
    private readonly INodeCommandBroker _broker;
    private readonly object _syncRoot = new();

    private CancellationTokenSource? _cts;
    private Task _loopTask = Task.CompletedTask;
    private MotorRealtimeData _lastData = MotorRealtimeData.Empty;
    private DateTime _lastSlowPollUtc = DateTime.MinValue;

    public event Action<MotorRealtimeData>? DataUpdated;

    public int FastIntervalMs { get; }
    public int SlowIntervalMs { get; }
    public bool IsRunning => _cts is not null;

    public SdoRealtimeMonitor(
        byte nodeId,
        ISdoClient sdo,
        INodeCommandBroker broker,
        int fastIntervalMs = 100,
        int slowIntervalMs = 500)
    {
        _nodeId = nodeId;
        _sdo = sdo;
        _broker = broker;
        FastIntervalMs = Math.Clamp(fastIntervalMs, 20, 5000);
        SlowIntervalMs = Math.Clamp(slowIntervalMs, FastIntervalMs, 10000);
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _lastSlowPollUtc = DateTime.UtcNow.AddMilliseconds(-SlowIntervalMs);
        _loopTask = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Stop()
    {
        var cts = _cts;
        if (cts is null) return;
        _cts = null;

        cts.Cancel();
        _ = ObserveStopAsync(_loopTask, cts);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(FastIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_broker.IsBusy(_nodeId, NodeTaskKind.Write))
                    continue;

                bool includeSlow = (DateTime.UtcNow - _lastSlowPollUtc).TotalMilliseconds >= SlowIntervalMs;
                bool changed = await PollOnceAsync(includeSlow, ct).ConfigureAwait(false);
                if (includeSlow)
                    _lastSlowPollUtc = DateTime.UtcNow;

                if (!changed)
                    continue;

                MotorRealtimeData snapshot;
                lock (_syncRoot)
                {
                    snapshot = _lastData with { Timestamp = DateTime.Now };
                    _lastData = snapshot;
                }
                DataUpdated?.Invoke(snapshot);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<bool> PollOnceAsync(bool includeSlow, CancellationToken ct)
    {
        MotorRealtimeData next;
        lock (_syncRoot) next = _lastData;

        bool changed = false;

        // 快速字段（100ms）
        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return false;
        if (await ReadInt16Async(0x3000, 0x00, ct) is { Success: true } vel && vel.Value != next.ActualVelocity)
        {
            next = next with { ActualVelocity = vel.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadInt32Async(0x3001, 0x00, ct) is { Success: true } absPos && absPos.Value != next.AbsolutePosition)
        {
            next = next with { AbsolutePosition = absPos.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadInt16Async(0x3004, 0x00, ct) is { Success: true } tq && tq.Value != next.ActualTorque)
        {
            next = next with { ActualTorque = tq.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadInt16Async(0x3005, 0x00, ct) is { Success: true } current && current.Value != next.ActualCurrent)
        {
            next = next with { ActualCurrent = current.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadUInt16Async(0x3009, 0x00, ct) is { Success: true } busV && busV.Value != next.BusVoltage)
        {
            next = next with { BusVoltage = busV.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadUInt16Async(0x6041, 0x00, ct) is { Success: true } sw && sw.Value != next.StatusWord)
        {
            next = next with
            {
                StatusWord = sw.Value,
                State = Cia402StatusWord.Decode(sw.Value)
            };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadByteAsync(0x6061, 0x00, ct) is { Success: true } mode && mode.Value != next.ActualMode)
        {
            next = next with { ActualMode = mode.Value };
            changed = true;
        }

        if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
        if (await ReadInt32Async(0x6064, 0x00, ct) is { Success: true } userPos && userPos.Value != next.UserPosition)
        {
            next = next with { UserPosition = userPos.Value };
            changed = true;
        }

        // 慢速字段（500ms）
        if (includeSlow)
        {
            if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
            if (await ReadUInt32Async(0x300A, 0x00, ct) is { Success: true } alarm && alarm.Value != next.AlarmCode)
            {
                next = next with { AlarmCode = alarm.Value };
                changed = true;
            }

            if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
            if (await ReadUInt16Async(0x300D, 0x00, ct) is { Success: true } coilT && coilT.Value != next.CoilTemperature)
            {
                next = next with { CoilTemperature = coilT.Value };
                changed = true;
            }

            if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
            if (await ReadUInt16Async(0x300E, 0x00, ct) is { Success: true } moduleT && moduleT.Value != next.ModuleTemperature)
            {
                next = next with { ModuleTemperature = moduleT.Value };
                changed = true;
            }

            if (_broker.IsBusy(_nodeId, NodeTaskKind.Write)) return changed;
            if (await ReadUInt32Async(0x300F, 0x00, ct) is { Success: true } enc2 && enc2.Value != next.Encoder2Position)
            {
                next = next with { Encoder2Position = enc2.Value };
                changed = true;
            }
        }

        if (changed)
        {
            lock (_syncRoot) _lastData = next;
        }
        return changed;
    }

    private async Task<(bool Success, byte Value)> ReadByteAsync(ushort index, byte sub, CancellationToken ct)
    {
        var result = await _sdo.ReadAsync(_nodeId, new OdAddress(index, sub), ct).ConfigureAwait(false);
        if (!result.Success || result.Data is null || result.Data.Length < 1) return (false, 0);
        return (true, result.Data[0]);
    }

    private async Task<(bool Success, short Value)> ReadInt16Async(ushort index, byte sub, CancellationToken ct)
    {
        var result = await _sdo.ReadAsync(_nodeId, new OdAddress(index, sub), ct).ConfigureAwait(false);
        if (!result.Success || result.Data is null || result.Data.Length < 2) return (false, 0);
        return (true, BitConverter.ToInt16(result.Data, 0));
    }

    private async Task<(bool Success, ushort Value)> ReadUInt16Async(ushort index, byte sub, CancellationToken ct)
    {
        var result = await _sdo.ReadAsync(_nodeId, new OdAddress(index, sub), ct).ConfigureAwait(false);
        if (!result.Success || result.Data is null || result.Data.Length < 2) return (false, 0);
        return (true, BitConverter.ToUInt16(result.Data, 0));
    }

    private async Task<(bool Success, int Value)> ReadInt32Async(ushort index, byte sub, CancellationToken ct)
    {
        var result = await _sdo.ReadAsync(_nodeId, new OdAddress(index, sub), ct).ConfigureAwait(false);
        if (!result.Success || result.Data is null || result.Data.Length < 4) return (false, 0);
        return (true, BitConverter.ToInt32(result.Data, 0));
    }

    private async Task<(bool Success, uint Value)> ReadUInt32Async(ushort index, byte sub, CancellationToken ct)
    {
        var result = await _sdo.ReadAsync(_nodeId, new OdAddress(index, sub), ct).ConfigureAwait(false);
        if (!result.Success || result.Data is null || result.Data.Length < 4) return (false, 0);
        return (true, BitConverter.ToUInt32(result.Data, 0));
    }

    public void Dispose() => Stop();

    private static async Task ObserveStopAsync(Task loopTask, CancellationTokenSource cts)
    {
        try
        {
            await loopTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SdoRealtimeMonitor stop error: {ex}");
        }
        finally
        {
            cts.Dispose();
        }
    }
}
