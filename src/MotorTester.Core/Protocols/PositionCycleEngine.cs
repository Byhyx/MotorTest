namespace MotorTester.Core.Protocols;

/// <summary>
/// 位置往复运动引擎（Core 层，PeriodicTimer 驱动）
/// - 在位置 A / B 之间来回运动
/// - 到位判断：|actualPos - targetPos| ≤ positionWindow
/// - LoopCount = 0 无限循环；> 0 完成后触发 Completed 事件并停止
/// </summary>
public sealed class PositionCycleEngine : IDisposable
{
    private readonly Func<int, CancellationToken, Task<bool>> _setPosition;
    private readonly Func<int> _getActualPosition;

    private CancellationTokenSource? _cts;
    private Task? _runTask;

    public event Action? Completed;
    public event Action<string>? StatusChanged;

    public bool IsRunning => _runTask is { IsCompleted: false };

    public PositionCycleEngine(
        Func<int, CancellationToken, Task<bool>> setPosition,
        Func<int> getActualPosition)
    {
        _setPosition      = setPosition;
        _getActualPosition = getActualPosition;
    }

    /// <summary>启动往复运动</summary>
    public void Start(int positionA, int positionB, int positionWindow, int loopCount)
    {
        Stop();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(positionA, positionB, positionWindow, loopCount, _cts.Token);
    }

    /// <summary>停止往复运动</summary>
    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task RunAsync(int posA, int posB, int window, int loopCount, CancellationToken ct)
    {
        int completed = 0;
        bool toB = true; // 先运动到 B

        StatusChanged?.Invoke($"启动往复运动 A={posA} B={posB} 窗口={window}");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                int target = toB ? posB : posA;

                if (!await _setPosition(target, ct))
                {
                    StatusChanged?.Invoke("位置指令发送失败，停止");
                    return;
                }

                StatusChanged?.Invoke($"运动至 {(toB ? "B" : "A")}={target}");

                // 等待到位
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
                while (await timer.WaitForNextTickAsync(ct))
                {
                    int actual = _getActualPosition();
                    if (Math.Abs(actual - target) <= window)
                        break;
                }

                toB = !toB;

                // 每完成一个来回（A→B→A）计一次
                if (toB) // 刚从 B 回到 A，完成一次循环
                {
                    completed++;
                    StatusChanged?.Invoke($"完成第 {completed} 次循环");

                    if (loopCount > 0 && completed >= loopCount)
                    {
                        StatusChanged?.Invoke("往复运动完成");
                        Completed?.Invoke();
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }

        StatusChanged?.Invoke("往复运动已停止");
    }

    public void Dispose() => Stop();
}
