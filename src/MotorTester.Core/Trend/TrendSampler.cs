using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

/// <summary>
/// 订阅 IMotorController.DataUpdated，按 PeriodicTimer 节流写入 TrendDataBuffer。
/// 采集与 UI 渲染完全解耦：DataUpdated 事件直接写入缓冲，timer 只做节流快照。
/// </summary>
public sealed class TrendSampler : IDisposable
{
    private readonly TrendDataBuffer  _buffer;
    private readonly IMotorController _motor;

    private int _intervalMs;
    private CancellationTokenSource _cts      = new();
    private Task                    _timerTask = Task.CompletedTask;
    private readonly SemaphoreSlim  _restartLock = new(1, 1);

    // 最新一帧数据（DataUpdated 事件线程写，timer 线程读）
    private volatile MotorRealtimeData? _latest;

    public TrendDataBuffer Buffer      => _buffer;
    public bool            IsRecording { get; private set; }

    public int IntervalMs
    {
        get => _intervalMs;
        set
        {
            var clamped = Math.Clamp(value, 10, 1000);
            if (clamped == _intervalMs) return;
            _intervalMs = clamped;
            if (IsRecording) _ = RestartTimerAsync();
        }
    }

    public TrendSampler(IMotorController motor, int intervalMs = 50)
    {
        _motor      = motor;
        _buffer     = new TrendDataBuffer();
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

    private void OnDataUpdated(MotorRealtimeData data) => _latest = data;

    private void StartTimer()
    {
        _cts       = new CancellationTokenSource();
        _timerTask = RunAsync(_cts.Token);
    }

    // 用 SemaphoreSlim 防止并发 Restart 竞态
    private async Task RestartTimerAsync()
    {
        await _restartLock.WaitAsync();
        try
        {
            _cts.Cancel();
            try { await _timerTask.ConfigureAwait(false); } catch { /* 已取消，忽略 */ }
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
                var data = _latest;
                if (data is null) continue;
                _buffer.AddBatch(data.Timestamp, data);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _motor.DataUpdated -= OnDataUpdated;
        _cts.Cancel();
        _restartLock.Dispose();
    }
}
