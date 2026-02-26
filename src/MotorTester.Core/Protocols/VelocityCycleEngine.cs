namespace MotorTester.Core.Protocols;

/// <summary>
/// 速度正反转循环引擎
/// - 正转维持 forwardMs → 停止 stopMs → 反转维持 reverseMs → 停止 stopMs → 循环
/// - loopCount = 0 无限循环；> 0 完成后触发 Completed
/// </summary>
public sealed class VelocityCycleEngine : IDisposable
{
    private readonly Func<int, CancellationToken, Task<bool>> _setVelocity;

    private CancellationTokenSource? _cts;
    private Task? _runTask;

    public event Action? Completed;
    public event Action<string>? StatusChanged;

    public bool IsRunning => _runTask is { IsCompleted: false };

    public VelocityCycleEngine(Func<int, CancellationToken, Task<bool>> setVelocity)
    {
        _setVelocity = setVelocity;
    }

    /// <param name="rpm">运动速度（正值），正反转均使用此速度</param>
    /// <param name="forwardMs">正转持续时间 ms</param>
    /// <param name="reverseMs">反转持续时间 ms</param>
    /// <param name="stopMs">换向停止时间 ms</param>
    /// <param name="loopCount">循环次数，0 = 无限</param>
    public void Start(int rpm, int forwardMs, int reverseMs, int stopMs, int loopCount)
    {
        Stop();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(rpm, forwardMs, reverseMs, stopMs, loopCount, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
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

                // 停止
                await _setVelocity(0, ct);
                if (stopMs > 0)
                {
                    StatusChanged?.Invoke("停止中...");
                    await Task.Delay(stopMs, ct);
                }

                // 反转
                if (!await _setVelocity(-rpm, ct)) { StatusChanged?.Invoke("速度指令失败，停止"); return; }
                StatusChanged?.Invoke($"反转 {-rpm}rpm");
                await Task.Delay(reverseMs, ct);

                // 停止
                await _setVelocity(0, ct);

                completed++;
                StatusChanged?.Invoke($"完成第 {completed} 次循环");

                if (loopCount > 0 && completed >= loopCount)
                {
                    StatusChanged?.Invoke("正反转循环完成");
                    Completed?.Invoke();
                    return;
                }

                // 换向停止等待（仅在继续下一次循环时才等待）
                if (stopMs > 0)
                {
                    StatusChanged?.Invoke("停止中...");
                    await Task.Delay(stopMs, ct);
                }
            }
        }
        catch (OperationCanceledException) { }

        await _setVelocity(0, default);
        StatusChanged?.Invoke("正反转循环已停止");
    }

    public void Dispose() => Stop();
}
