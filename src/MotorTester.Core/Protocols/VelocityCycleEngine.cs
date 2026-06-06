using MotorTester.Core.Configuration;

namespace MotorTester.Core.Protocols;

/// <summary>
/// 速度正反转循环引擎
/// - 正转维持 forwardMs → 速度归零 → 停止 stopMs → 反转维持 reverseMs → 速度归零 → 停止 stopMs → 循环
/// - 单方向模式：按 rpm 方向持续运行 forwardMs 后停下，按 loopCount 循环
/// - loopCount = 0 无限循环；> 0 完成后触发 Completed
/// </summary>
public sealed class VelocityCycleEngine : IDisposable
{
    private readonly Func<int, CancellationToken, Task<bool>> _setVelocity;
    private readonly Func<int> _getActualVelocity;
    private readonly ProtocolTimings _timings;

    private CancellationTokenSource? _cts;
    private Task? _runTask;

    public event Action? Completed;
    public event Action<string>? StatusChanged;

    public bool IsRunning => _runTask is { IsCompleted: false };

    public VelocityCycleEngine(
        Func<int, CancellationToken, Task<bool>> setVelocity,
        Func<int> getActualVelocity,
        ProtocolTimings timings)
    {
        _setVelocity = setVelocity;
        _getActualVelocity = getActualVelocity;
        _timings = timings;
    }

    /// <param name="rpm">运动速度（正值），正反转均使用此速度</param>
    /// <param name="forwardMs">正转持续时间 ms</param>
    /// <param name="reverseMs">反转持续时间 ms</param>
    /// <param name="stopMs">换向停止时间 ms（速度归零后才开始计时）</param>
    /// <param name="loopCount">循环次数，0 = 无限</param>
    /// <param name="motionMode">运动方式：正反转循环/单方向持续旋转</param>
    /// <param name="applyStopBeforeCompletion">
    /// 是否在“最后一次循环完成前”也应用 stopMs。用于外部以 loopCount=1 分段驱动时，保证方向切换边界也等待。
    /// </param>
    public void Start(
        int rpm,
        int forwardMs,
        int reverseMs,
        int stopMs,
        int loopCount,
        VelocityMotionMode motionMode = VelocityMotionMode.Bidirectional,
        bool applyStopBeforeCompletion = false)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(
            rpm,
            forwardMs,
            reverseMs,
            stopMs,
            loopCount,
            motionMode,
            applyStopBeforeCompletion,
            _cts.Token);
    }

    public void Stop()
    {
        _runTask = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        StatusChanged?.Invoke("收到引擎停止指令");
    }

    /// <summary>等待实际速度归零，超时后继续</summary>
    private async Task<TimeSpan> WaitForZeroAsync(CancellationToken ct)
    {
        var startedUtc = DateTime.UtcNow;
        var deadline = DateTime.UtcNow.AddMilliseconds(_timings.VelocityZeroTimeoutMs);
        while (!ct.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (Math.Abs(_getActualVelocity()) <= _timings.VelocityZeroThresholdRpm)
                return DateTime.UtcNow - startedUtc;
            await Task.Delay(_timings.VelocityZeroPollingMs, ct);
        }

        ct.ThrowIfCancellationRequested();
        return DateTime.UtcNow - startedUtc;
    }

    private async Task RunAsync(
        int rpm,
        int forwardMs,
        int reverseMs,
        int stopMs,
        int loopCount,
        VelocityMotionMode motionMode,
        bool applyStopBeforeCompletion,
        CancellationToken ct)
    {
        int completed = 0;
        var absRpm = Math.Abs(rpm);
        var runRpm = motionMode == VelocityMotionMode.SingleDirection ? rpm : absRpm;
        StatusChanged?.Invoke(
            $"速度循环启动 方式={motionMode} 速度={runRpm}rpm 正转/持续={forwardMs}ms 反转={reverseMs}ms 停止={stopMs}ms " +
            $"循环={(loopCount == 0 ? "∞" : loopCount)}");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();

                if (motionMode == VelocityMotionMode.SingleDirection)
                {
                    if (!await _setVelocity(runRpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                    StatusChanged?.Invoke($"单方向旋转 {runRpm}rpm");
                    await Task.Delay(forwardMs, ct);

                    await _setVelocity(0, ct);
                    StatusChanged?.Invoke("等待速度归零...");
                    var zeroWait = await WaitForZeroAsync(ct);
                    StatusChanged?.Invoke($"速度归零耗时 {zeroWait.TotalMilliseconds:F0}ms");

                    completed++;
                    StatusChanged?.Invoke($"完成第 {completed} 次循环");

                    if (loopCount > 0 && completed >= loopCount)
                    {
                        StatusChanged?.Invoke("单方向循环完成");
                        Completed?.Invoke();
                        return;
                    }

                    continue;
                }

                // 正转
                if (!await _setVelocity(absRpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                StatusChanged?.Invoke($"正转 {absRpm}rpm");
                await Task.Delay(forwardMs, ct);

                // 发停止指令，等速度归零，再计时 stopMs
                await _setVelocity(0, ct);
                StatusChanged?.Invoke("等待速度归零...");
                var forwardZeroWait = await WaitForZeroAsync(ct);
                if (stopMs > 0)
                {
                    StatusChanged?.Invoke($"速度归零耗时 {forwardZeroWait.TotalMilliseconds:F0}ms，换向停止 {stopMs}ms...");
                    await Task.Delay(stopMs, ct);
                }

                // 反转
                if (!await _setVelocity(-absRpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                StatusChanged?.Invoke($"反转 {-absRpm}rpm");
                await Task.Delay(reverseMs, ct);

                // 发停止指令，等速度归零，再计时 stopMs
                await _setVelocity(0, ct);
                StatusChanged?.Invoke("等待速度归零...");
                var reverseZeroWait = await WaitForZeroAsync(ct);

                completed++;
                StatusChanged?.Invoke($"完成第 {completed} 次循环");
                var isCompleted = loopCount > 0 && completed >= loopCount;

                if (stopMs > 0 && (!isCompleted || applyStopBeforeCompletion))
                {
                    StatusChanged?.Invoke($"速度归零耗时 {reverseZeroWait.TotalMilliseconds:F0}ms，换向停止 {stopMs}ms...");
                    await Task.Delay(stopMs, ct);
                }

                if (isCompleted)
                {
                    StatusChanged?.Invoke("正反转循环完成");
                    Completed?.Invoke();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }

        StatusChanged?.Invoke("正反转循环已停止");
    }

    public void Dispose() => Stop();
}
