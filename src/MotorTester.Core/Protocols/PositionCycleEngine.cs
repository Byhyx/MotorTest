using MotorTester.Core.Configuration;

namespace MotorTester.Core.Protocols;

/// <summary>
/// 位置往复运动引擎（Core 层，PeriodicTimer 驱动）
/// - 在位置 A / B 之间来回运动
/// - 到位判断：先等速度降至 profileVelocity×1%（最小 1 rpm），再检查 |actualPos - targetPos| ≤ positionWindow
/// - 端点停留：每次到位确认后、反向运动前可停留 dwellMs 毫秒（0 = 不停留；最终循环完成不留停；可被 Stop 立即打断）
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
    /// <param name="dwellMs">端点停留 ms，0 = 不停留；每次到位确认后、反向运动前停留（最终循环完成不留停）</param>
    public void Start(int positionA, int positionB, int positionWindow, int loopCount,
                      int profileVelocity = 0, int accelMs = 0, int decelMs = 0, int dwellMs = 0)
    {
        Stop();
        _cts = new CancellationTokenSource();
        _runTask = RunAsync(positionA, positionB, positionWindow, loopCount,
                            profileVelocity, accelMs, decelMs, dwellMs, _cts.Token);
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
                                int profileVelocity, int accelMs, int decelMs, int dwellMs,
                                CancellationToken ct)
    {
        int completed = 0;
        bool toB = true;

        if (profileVelocity > 0) await _setProfileVelocity(profileVelocity, ct);
        if (accelMs > 0)         await _setProfileAccel(accelMs, ct);
        if (decelMs > 0)         await _setProfileDecel(decelMs, ct);

        // 速度门限 = profileVelocity 的 1%，最小 1 rpm
        int velThreshold = profileVelocity > 0 ? Math.Max(1, profileVelocity / 100) : 1;
        // 启动判定门限：明显高于到位门限，避免起步瞬间速度为 0 被误判为"已停稳"
        int moveThreshold = Math.Max(3, velThreshold * 3);
        const int arriveConfirmCount = 3;      // 连续 N 次确认才算到位
        const int noMotionWarnMs = 3000;       // 3s 未检测到运动给出提示
        const int alreadyThereMs = 1000;       // 目标本来就在窗口内时的启动等待时间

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
                int legStartPos = _getActualPosition();

                if (!await _setPosition(target, ct))
                {
                    StatusChanged?.Invoke("位置指令发送失败，停止");
                    return;
                }

                StatusChanged?.Invoke($"运动至 {(toB ? "B" : "A")}={target}");

                // 到位判断（防误判）：
                // 1) 先确认电机确实开始运动（速度超过 moveThreshold 或位置离开起点）
                // 2) 运动后要求 速度 ≤ velThreshold 且 位置误差 ≤ window 连续 N 次
                // 3) 若目标本来就在窗口内，启动等待 alreadyThereMs 后按已到位处理
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.PositionArrivalPollingMs));
                bool motionStarted = false;
                bool noMotionWarned = false;
                int arriveConfirm = 0;
                int basePos = legStartPos;
                DateTime legStartUtc = DateTime.UtcNow;
                int lastPos = legStartPos;

                while (await timer.WaitForNextTickAsync(ct))
                {
                    short vel = _getActualVelocity();
                    int pos = _getActualPosition();
                    lastPos = pos;

                    if (!motionStarted &&
                        (Math.Abs(vel) > moveThreshold ||
                         Math.Abs(pos - basePos) > Math.Max(window, 1)))
                    {
                        motionStarted = true;
                        arriveConfirm = 0;
                    }

                    if (!motionStarted)
                    {
                        bool alreadyThere =
                            Math.Abs(pos - target) <= window &&
                            Math.Abs(vel) <= velThreshold;

                        if (alreadyThere &&
                            (DateTime.UtcNow - legStartUtc).TotalMilliseconds >= alreadyThereMs)
                        {
                            if (++arriveConfirm >= arriveConfirmCount)
                                break;
                        }
                        else
                        {
                            arriveConfirm = 0;
                        }

                        if (!noMotionWarned &&
                            (DateTime.UtcNow - legStartUtc).TotalMilliseconds >= noMotionWarnMs)
                        {
                            noMotionWarned = true;
                            StatusChanged?.Invoke("未检测到电机运动，请检查使能/模式/限位");
                        }
                        continue;
                    }

                    bool slow = Math.Abs(vel) <= velThreshold;
                    bool inWindow = Math.Abs(pos - target) <= window;
                    arriveConfirm = slow && inWindow ? arriveConfirm + 1 : 0;
                    if (arriveConfirm >= arriveConfirmCount)
                        break;
                }

                StatusChanged?.Invoke($"到达 {(toB ? "B" : "A")} 实际={lastPos}");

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

                // 端点停留：每次到位确认后、反向运动前停留（最终循环完成路径已在上方 return，不留停）
                if (dwellMs > 0)
                {
                    StatusChanged?.Invoke($"端点停留 {dwellMs}ms");
                    await Task.Delay(dwellMs, ct);
                }
            }
        }
        catch (OperationCanceledException) { }

        StatusChanged?.Invoke("往复运动已停止");
    }

    public void Dispose() => Stop();
}
