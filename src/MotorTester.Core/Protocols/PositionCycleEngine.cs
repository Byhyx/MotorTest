using MotorTester.Core.Configuration;

namespace MotorTester.Core.Protocols;

/// <summary>
/// 位置往复运动引擎（Core 层，PeriodicTimer 驱动）
/// - 在位置 A / B 之间来回运动
/// - 到位判断：先等速度降至 profileVelocity×1%（最小 1 rpm），再检查 |actualPos - targetPos| ≤ positionWindow
/// - LoopCount = 0 无限循环；> 0 完成后触发 Completed 事件并停止
/// </summary>
public sealed class PositionCycleEngine : IDisposable
{
    private readonly Func<int, CancellationToken, Task<bool>> _setPosition;
    private readonly Func<int, CancellationToken, Task<bool>> _setProfileVelocity;
    private readonly Func<int, CancellationToken, Task<bool>> _setProfileAccel;
    private readonly Func<int, CancellationToken, Task<bool>> _setProfileDecel;
    private readonly Func<int>   _getActualPosition;
    private readonly Func<short> _getActualVelocity;
    private readonly ProtocolTimings _timings;

    private CancellationTokenSource? _cts;
    private Task? _runTask;

    public event Action? Completed;
    public event Action<string>? StatusChanged;

    public bool IsRunning => _runTask is { IsCompleted: false };

    public PositionCycleEngine(
        Func<int, CancellationToken, Task<bool>> setPosition,
        Func<int, CancellationToken, Task<bool>> setProfileVelocity,
        Func<int, CancellationToken, Task<bool>> setProfileAccel,
        Func<int, CancellationToken, Task<bool>> setProfileDecel,
        Func<int>   getActualPosition,
        Func<short> getActualVelocity,
        ProtocolTimings timings)
    {
        _setPosition        = setPosition;
        _setProfileVelocity = setProfileVelocity;
        _setProfileAccel    = setProfileAccel;
        _setProfileDecel    = setProfileDecel;
        _getActualPosition  = getActualPosition;
        _getActualVelocity  = getActualVelocity;
        _timings            = timings;
    }

    /// <summary>启动往复运动</summary>
    /// <param name="profileVelocity">运动速度 rpm，写 0x6081；0 = 不修改（速度门限自动取该值的 1%，最小 1 rpm）</param>
    /// <param name="accelMs">加速时间 ms，写 0x6083；0 = 不修改</param>
    /// <param name="decelMs">减速时间 ms，写 0x6084；0 = 不修改</param>
    public void Start(int positionA, int positionB, int positionWindow, int loopCount,
                      int profileVelocity = 0, int accelMs = 0, int decelMs = 0)
    {
        Stop();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(positionA, positionB, positionWindow, loopCount,
                            profileVelocity, accelMs, decelMs, _cts.Token);
    }

    public void Stop()
    {
        _runTask = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        StatusChanged?.Invoke("收到引擎停止指令");
    }

    private async Task RunAsync(int posA, int posB, int window, int loopCount,
                                int profileVelocity, int accelMs, int decelMs,
                                CancellationToken ct)
    {
        int completed = 0;
        bool toB = true;

        if (profileVelocity > 0) await _setProfileVelocity(profileVelocity, ct);
        if (accelMs > 0)         await _setProfileAccel(accelMs, ct);
        if (decelMs > 0)         await _setProfileDecel(decelMs, ct);

        // 速度门限 = profileVelocity 的 1%，最小 1 rpm
        int velThreshold = profileVelocity > 0 ? Math.Max(1, profileVelocity / 100) : 1;

        StatusChanged?.Invoke(
            $"启动往复运动 A={posA} B={posB} 误差={window} " +
            $"速度={(profileVelocity > 0 ? profileVelocity + "rpm" : "不变")} " +
            $"加速={(accelMs > 0 ? accelMs + "ms" : "不变")} " +
            $"减速={(decelMs > 0 ? decelMs + "ms" : "不变")} " +
            $"速度门限=±{velThreshold}rpm");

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

                // 两阶段到位判断：
                // 阶段1 — 等待速度降至 ±velThreshold rpm
                // 阶段2 — 速度稳定后确认位置误差 ≤ window
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.PositionArrivalPollingMs));
                bool velocitySettled = false;
                while (await timer.WaitForNextTickAsync(ct))
                {
                    short vel = _getActualVelocity();
                    if (!velocitySettled)
                    {
                        if (Math.Abs(vel) <= velThreshold)
                            velocitySettled = true;
                    }
                    else
                    {
                        if (Math.Abs(_getActualPosition() - target) <= window)
                            break;
                    }
                }

                toB = !toB;

                if (toB)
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
