using System.Diagnostics;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

public sealed class TrendSampler : IDisposable
{
    private static readonly TrendChannel[] OrderedChannels = Enum.GetValues<TrendChannel>();

    private readonly TrendDataBuffer _buffer;
    private readonly IMotorController _motor;

    private int _intervalMs;
    private CancellationTokenSource _cts = new();
    private Task _timerTask = Task.CompletedTask;
    private readonly SemaphoreSlim _restartLock = new(1, 1);

    private volatile MotorRealtimeData? _latest;

    private readonly object _aggLock = new();
    private readonly double[] _minValues = new double[OrderedChannels.Length];
    private readonly double[] _maxValues = new double[OrderedChannels.Length];
    private readonly double[] _latestValues = new double[OrderedChannels.Length];
    private readonly double[] _tickMin = new double[OrderedChannels.Length];
    private readonly double[] _tickMax = new double[OrderedChannels.Length];
    private readonly double[] _tickLatest = new double[OrderedChannels.Length];
    private bool _hasEnvelope;

    private readonly DateTime _monoBaseUtc = DateTime.UtcNow;
    private readonly Stopwatch _monoClock = Stopwatch.StartNew();

    public TrendDataBuffer Buffer => _buffer;
    public bool IsRecording { get; private set; }

    public int IntervalMs
    {
        get => _intervalMs;
        set
        {
            int clamped = Math.Clamp(value, 10, 1000);
            if (clamped == _intervalMs) return;
            _intervalMs = clamped;
            if (IsRecording) _ = RestartTimerAsync();
        }
    }

    public TrendSampler(IMotorController motor, int intervalMs = 50)
    {
        _motor = motor;
        _buffer = new TrendDataBuffer();
        _intervalMs = Math.Clamp(intervalMs, 10, 1000);
        _motor.DataUpdated += OnDataUpdated;
    }

    public void StartRecording()
    {
        if (IsRecording) return;
        IsRecording = true;
        StartTimer();
    }

    public void StopRecording()
    {
        if (!IsRecording) return;
        IsRecording = false;
        _cts.Cancel();
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _latest = data;

        lock (_aggLock)
        {
            for (int i = 0; i < OrderedChannels.Length; i++)
            {
                double v = GetChannelValue(data, OrderedChannels[i]);
                _latestValues[i] = v;

                if (!_hasEnvelope)
                {
                    _minValues[i] = v;
                    _maxValues[i] = v;
                    continue;
                }

                if (v < _minValues[i]) _minValues[i] = v;
                if (v > _maxValues[i]) _maxValues[i] = v;
            }

            _hasEnvelope = true;
        }
    }

    private void StartTimer()
    {
        _cts = new CancellationTokenSource();
        _timerTask = RunAsync(_cts.Token);
    }

    private async Task RestartTimerAsync()
    {
        await _restartLock.WaitAsync();
        try
        {
            _cts.Cancel();
            try { await _timerTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            if (IsRecording) StartTimer();
        }
        finally
        {
            _restartLock.Release();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_intervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var latest = _latest;
                if (latest is null) continue;

                CaptureEnvelope(latest, _tickMin, _tickMax, _tickLatest);
                _buffer.AddBatchEnvelope(GetMonotonicTime(), _tickMin, _tickMax, _tickLatest);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CaptureEnvelope(MotorRealtimeData latest, double[] minDest, double[] maxDest, double[] latestDest)
    {
        lock (_aggLock)
        {
            if (_hasEnvelope)
            {
                Array.Copy(_minValues, minDest, OrderedChannels.Length);
                Array.Copy(_maxValues, maxDest, OrderedChannels.Length);
                Array.Copy(_latestValues, latestDest, OrderedChannels.Length);
                _hasEnvelope = false;
                return;
            }
        }

        for (int i = 0; i < OrderedChannels.Length; i++)
        {
            double v = GetChannelValue(latest, OrderedChannels[i]);
            minDest[i] = v;
            maxDest[i] = v;
            latestDest[i] = v;
        }
    }

    private DateTime GetMonotonicTime() => _monoBaseUtc + _monoClock.Elapsed;

    private static double GetChannelValue(MotorRealtimeData d, TrendChannel ch) => ch switch
    {
        TrendChannel.Speed => d.ActualVelocity,
        TrendChannel.AbsPosition => d.AbsolutePosition,
        TrendChannel.Torque => d.ActualTorque,
        TrendChannel.Current => d.ActualCurrent / 10.0,
        TrendChannel.Voltage => d.BusVoltage,
        TrendChannel.CoilTemp => d.CoilTemperature,
        TrendChannel.ModuleTemp => d.ModuleTemperature,
        TrendChannel.Encoder2 => d.Encoder2Position,
        TrendChannel.UserPosition => d.UserPosition,
        _ => 0
    };

    public void Dispose()
    {
        _motor.DataUpdated -= OnDataUpdated;
        _cts.Cancel();
        try
        {
            _timerTask.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _cts.Dispose();
        }
        _restartLock.Dispose();
    }
}
