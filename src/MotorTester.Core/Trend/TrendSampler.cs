using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

/// <summary>
/// 订阅 IMotorController.DataUpdated，按 PeriodicTimer 节流写入 TrendDataBuffer。
/// 每个节点独立一个 TrendSampler 实例。
/// </summary>
public sealed class TrendSampler : IDisposable
{
    private readonly TrendDataBuffer _buffer;
    private readonly IMotorController _motor;

    private int _intervalMs;
    private CancellationTokenSource _cts = new();
    private Task _timerTask = Task.CompletedTask;

    // 最新一帧数据（由 DataUpdated 事件线程写入，timer 线程读取）
    private volatile MotorRealtimeData? _latest;

    public TrendDataBuffer Buffer => _buffer;

    public int IntervalMs
    {
        get => _intervalMs;
        set
        {
            var clamped = Math.Clamp(value, 10, 1000);
            if (clamped == _intervalMs) return;
            _intervalMs = clamped;
            RestartTimer();
        }
    }

    public bool IsRecording { get; private set; }

    public TrendSampler(IMotorController motor, int intervalMs = 50)
    {
        _motor      = motor;
        _buffer     = new TrendDataBuffer();
        _intervalMs = Math.Clamp(intervalMs, 10, 1000);

        _motor.DataUpdated += OnDataUpdated;
        // 不自动开始，需调用 StartRecording()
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
        _cts = new CancellationTokenSource();
        _timerTask = RunAsync(_cts.Token);
    }

    private void RestartTimer()
    {
        _cts.Cancel();
        if (IsRecording)
            _timerTask.ContinueWith(_ => StartTimer());
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_intervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var data = _latest;
                if (data is null) continue;
                var t = data.Timestamp;
                _buffer.Add(TrendChannel.Speed,        t, data.ActualVelocity);
                _buffer.Add(TrendChannel.AbsPosition,  t, data.AbsolutePosition);
                _buffer.Add(TrendChannel.Torque,       t, data.ActualTorque);
                _buffer.Add(TrendChannel.Current,      t, data.ActualCurrent / 10.0);
                _buffer.Add(TrendChannel.Voltage,      t, data.BusVoltage);
                _buffer.Add(TrendChannel.CoilTemp,     t, data.CoilTemperature);
                _buffer.Add(TrendChannel.ModuleTemp,   t, data.ModuleTemperature);
                _buffer.Add(TrendChannel.Encoder2,     t, data.Encoder2Position);
                _buffer.Add(TrendChannel.UserPosition, t, data.UserPosition);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _motor.DataUpdated -= OnDataUpdated;
        _cts.Cancel();
    }
}
