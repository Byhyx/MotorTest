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

    private TrendRecordCapture? _activeCapture;

    public TrendDataBuffer Buffer => _buffer;
    public bool IsRecording { get; private set; }

    /// <summary>最近一次 StartRecording 创建的采集记录捕获对象（停止后仍保留，供调用方 Complete）</summary>
    public TrendRecordCapture? ActiveCapture => Volatile.Read(ref _activeCapture);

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

    /// <summary>
    /// 开始采集：清空待处理帧、创建并保存采集记录捕获对象、启动采样定时器。
    /// 若已在采集中，直接返回当前捕获对象。
    /// </summary>
    public TrendRecordCapture StartRecording()
    {
        if (IsRecording && ActiveCapture is { } active)
            return active;

        ClearPendingFrames();
        var capture = new TrendRecordCapture();
        Volatile.Write(ref _activeCapture, capture);
        IsRecording = true;
        StartTimer();
        return capture;
    }

    /// <summary>
    /// 停止采集：取消采样定时器并清空待处理帧。
    /// 不自动 Complete 捕获对象，由调用方在停止后调用 TrendRecordCapture.Complete 冻结记录。
    /// </summary>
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
                var capture = ActiveCapture;
                foreach (var data in batch)
                {
                    _buffer.AddBatch(time, data);
                    // 显示缓冲与采集记录共用同一采样时间
                    capture?.Append(time, data);
                }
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
