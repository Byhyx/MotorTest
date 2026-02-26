using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

public enum TestSequenceState
{
    Idle,
    Running,   // 电机运行中（计时 RunTimeS）
    Stopping,  // 正在减速停止
    Waiting,   // 停止等待中（计时 StopTimeS）
}

/// <summary>耐久测试序列引擎（状态机：Idle→Running→Stopping→Waiting→Running…）</summary>
public sealed class TestSequenceEngine : IDisposable
{
    private readonly IMotorController _motor;
    private readonly TestDataRecorder _recorder = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;

    private CancellationTokenSource _cts = new();
    private Task _task = Task.CompletedTask;

    public TestSequenceState State { get; private set; } = TestSequenceState.Idle;
    public int CompletedLoops { get; private set; }
    public double PhaseElapsedS { get; private set; }
    public double PhaseTotalS { get; private set; }

    /// <summary>状态/进度变化通知（后台线程触发，需自行 Dispatch 到 UI）</summary>
    public event Action? StateChanged;

    public TestSequenceEngine(IMotorController motor)
    {
        _motor = motor;
        _motor.DataUpdated += d => _latestData = d;
    }

    public void Start(TestConfig config)
    {
        if (State != TestSequenceState.Idle) return;

        _cts = new CancellationTokenSource();
        CompletedLoops = 0;

        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
            _recorder.Open(config.RecordFilePath);

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop() => _cts.Cancel();

    private async Task RunAsync(TestConfig config, CancellationToken ct)
    {
        try
        {
            int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

            for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
            {
                // ── 运行阶段 ──────────────────────────────────────
                SetState(TestSequenceState.Running, config.RunTimeS);
                await _motor.SetVelocityAsync(config.TargetSpeedRpm, ct);
                await PhaseTimerAsync(config.RunTimeS, ct, loop, "Running");
                if (ct.IsCancellationRequested) break;

                // ── 停止阶段 ──────────────────────────────────────
                SetState(TestSequenceState.Stopping, 0);
                await _motor.StopAsync(ct);
                _recorder.Flush();

                // ── 等待阶段 ──────────────────────────────────────
                SetState(TestSequenceState.Waiting, config.StopTimeS);
                await PhaseTimerAsync(config.StopTimeS, ct, loop, "Waiting");
                if (ct.IsCancellationRequested) break;

                CompletedLoops = loop;
                StateChanged?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { await _motor.StopAsync(); } catch { }
            _recorder.Close();
            SetState(TestSequenceState.Idle, 0);
        }
    }

    private async Task PhaseTimerAsync(int totalS, CancellationToken ct, int loop, string phase)
    {
        PhaseTotalS = totalS;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));

        while (await timer.WaitForNextTickAsync(ct))
        {
            PhaseElapsedS = sw.Elapsed.TotalSeconds;
            StateChanged?.Invoke();

            if (_recorder.IsOpen)
                _recorder.Record(loop, phase, _latestData);

            if (PhaseElapsedS >= totalS) break;
        }
    }

    private void SetState(TestSequenceState s, double totalS)
    {
        State = s;
        PhaseElapsedS = 0;
        PhaseTotalS = totalS;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _motor.DataUpdated -= d => _latestData = d;
        _recorder.Dispose();
    }
}
