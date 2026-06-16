using System.Diagnostics;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

public sealed class TrendSampler : IDisposable
{
    private readonly TrendDataBuffer _buffer;
    private readonly IMotorController _motor;

    private int _intervalMs;
    private CancellationTokenSource _cts = new();
    private Task _timerTask = Task.CompletedTask;
    private readonly SemaphoreSlim _restartLock = new(1, 1);

    private readonly object _pendingLock = new();
    private readonly Queue<MotorRealtimeData> _pendingFrames = new();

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
        ClearPendingFrames();
        IsRecording = true;
        StartTimer();
    }

    public void StopRecording()
    {
        if (!IsRecording) return;
        IsRecording = false;
        _cts.Cancel();
        ClearPendingFrames();
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        if (!IsRecording)
            return;

        lock (_pendingLock)
            _pendingFrames.Enqueue(data);
    }

    private void ClearPendingFrames()
    {
        lock (_pendingLock)
            _pendingFrames.Clear();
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
                List<MotorRealtimeData>? batch = null;
                lock (_pendingLock)
                {
                    if (_pendingFrames.Count == 0) continue;
                    batch = new List<MotorRealtimeData>(_pendingFrames.Count);
                    while (_pendingFrames.Count > 0)
                        batch.Add(_pendingFrames.Dequeue());
                }

                var time = _monoBaseUtc + _monoClock.Elapsed;
                foreach (var data in batch)
                    _buffer.AddBatch(time, data);
            }
        }
        catch (OperationCanceledException)
        {
        }
        ClearPendingFrames();
    }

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
