using MotorTester.Core.Configuration;

namespace MotorTester.Core.Protocols;

/// <summary>
/// 速度正反转循环引擎
/// - 正转维持 forwardMs → 速度归零 → 停止 stopMs → 反转维持 reverseMs → 速度归零 → 停止 stopMs → 循环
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
    public void Start(int rpm, int forwardMs, int reverseMs, int stopMs, int loopCount)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(rpm, forwardMs, reverseMs, stopMs, loopCount, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _runTask?.Wait(TimeSpan.FromSeconds(2));
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>等待实际速度归零，超时后继续</summary>
    private async Task WaitForZeroAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(_timings.VelocityZeroTimeoutMs);
        while (!ct.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            if (Math.Abs(_getActualVelocity()) <= _timings.VelocityZeroThresholdRpm) return;
            await Task.Delay(_timings.VelocityZeroPollingMs, ct);
        }
    }

    private async Task RunAsync(int rpm, int forwardMs, int reverseMs, int stopMs,
                                int loopCount, CancellationToken ct)
    {
        int completed = 0;
        StatusChanged?.Invoke(
            $"正反转循环启动 速度={rpm}rpm 正转={forwardMs}ms 反转={reverseMs}ms 停止={stopMs}ms " +
            $"循环={(loopCount == 0 ? "∞" : loopCount)}");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 正转
                if (!await _setVelocity(rpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                StatusChanged?.Invoke($"正转 {rpm}rpm");
                await Task.Delay(forwardMs, ct);

                // 发停止指令，等速度归零，再计时 stopMs
                await _setVelocity(0, ct);
                StatusChanged?.Invoke("等待速度归零...");
                await WaitForZeroAsync(ct);
                if (stopMs > 0)
                {
                    StatusChanged?.Invoke("换向停止中...");
                    await Task.Delay(stopMs, ct);
                }

                // 反转
                if (!await _setVelocity(-rpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                StatusChanged?.Invoke($"反转 {-rpm}rpm");
                await Task.Delay(reverseMs, ct);

                // 发停止指令，等速度归零，再计时 stopMs
                await _setVelocity(0, ct);
                StatusChanged?.Invoke("等待速度归零...");
                await WaitForZeroAsync(ct);

                completed++;
                StatusChanged?.Invoke($"完成第 {completed} 次循环");

                if (loopCount > 0 && completed >= loopCount)
                {
                    StatusChanged?.Invoke("正反转循环完成");
                    Completed?.Invoke();
                    return;
                }

                // 下一循环前的停止等待
                if (stopMs > 0)
                {
                    StatusChanged?.Invoke("换向停止中...");
                    await Task.Delay(stopMs, ct);
                }
            }
        }
        catch (OperationCanceledException) { }

        StatusChanged?.Invoke("正反转循环已停止");
    }

    public void Dispose() => Stop();
}
