using System.Collections.Concurrent;
using System.Diagnostics;
using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Protocols;

/// <summary>
/// 位置往复引擎端点停留（dwellMs）测试。
/// 使用假委托：位置/速度立即模拟到位，仅按需要给一次非零速度触发"已开始运动"判定。
/// </summary>
public sealed class PositionCycleEngineDwellTests
{
    private const int PositionA = 0;
    private const int PositionB = 1000;
    private const int Window = 50;

    [Fact]
    public async Task EndpointDwell_DelaysNextLeg_AndSkipsAfterFinalCompletion()
    {
        const int dwellMs = 150;
        var fake = new FakeCycle();
        using var engine = CreateEngine(fake);

        var statuses = new ConcurrentQueue<(DateTime Time, string Message)>();
        var completedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.StatusChanged += msg => statuses.Enqueue((DateTime.UtcNow, msg));
        engine.Completed += () => completedTcs.TrySetResult();

        engine.Start(PositionA, PositionB, Window, loopCount: 1, dwellMs: dwellMs);

        await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // 一次循环 = 两段运动：B 到位 -> 停留 -> A 到位 -> 完成（完成不留停）
        var calls = fake.SetPositionCalls.ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal(PositionB, calls[0].Target);
        Assert.Equal(PositionA, calls[1].Target);

        var arrivals = statuses.Where(s => s.Message.StartsWith("到达")).ToArray();
        Assert.Equal(2, arrivals.Length);

        var dwell = Assert.Single(statuses, s => s.Message.StartsWith("端点停留"));
        Assert.Equal($"端点停留 {dwellMs}ms", dwell.Message);

        // 到达 B 后停留期间未发起下一段运动
        double gapMs = (calls[1].Time - arrivals[0].Time).TotalMilliseconds;
        Assert.True(gapMs >= dwellMs * 0.8,
            $"第二段运动在停留结束前发起：间隔 {gapMs:F0}ms < {dwellMs}ms");

        // 最终完成路径不执行停留：唯一的停留发生在第二段运动之前
        Assert.True(dwell.Time < calls[1].Time, "最终完成路径不应执行端点停留");
    }

    [Fact]
    public async Task Stop_DuringDwell_InterruptsImmediately_WithoutNextLeg()
    {
        const int dwellMs = 2000;
        var fake = new FakeCycle();
        using var engine = CreateEngine(fake);

        var dwellTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.StatusChanged += msg =>
        {
            if (msg.StartsWith("端点停留"))
                dwellTcs.TrySetResult();
            else if (msg == "往复运动已停止")
                stoppedTcs.TrySetResult();
        };

        engine.Start(PositionA, PositionB, Window, loopCount: 0, dwellMs: dwellMs);

        await dwellTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var sw = Stopwatch.StartNew();
        engine.Stop();
        await stoppedTcs.Task.WaitAsync(TimeSpan.FromSeconds(1.5));
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 1000,
            $"Stop 未能及时打断端点停留：{sw.ElapsedMilliseconds}ms");
        // 停留期间没有发起下一段运动
        Assert.Single(fake.SetPositionCalls);
        Assert.False(engine.IsRunning);
    }

    private static PositionCycleEngine CreateEngine(FakeCycle fake)
    {
        var timings = new ProtocolTimings { PositionArrivalPollingMs = 5 };
        return new PositionCycleEngine(
            (target, ct) => Task.FromResult(fake.SetPosition(target)),
            (rpm, ct) => Task.FromResult(true),
            (ms, ct) => Task.FromResult(true),
            (ms, ct) => Task.FromResult(true),
            () => fake.Position,
            () => fake.ReadVelocity(),
            timings);
    }

    /// <summary>假往复机构：setPosition 立即到位，速度仅在首次读取时非零（证明已运动）</summary>
    private sealed class FakeCycle
    {
        private int _position;
        private short _velocity;

        public ConcurrentQueue<(DateTime Time, int Target)> SetPositionCalls { get; } = new();

        public int Position => _position;

        public bool SetPosition(int target)
        {
            _position = target;
            _velocity = 50; // 下次轮询读到非零速度，触发"确实开始运动"判定
            SetPositionCalls.Enqueue((DateTime.UtcNow, target));
            return true;
        }

        public short ReadVelocity()
        {
            short value = _velocity;
            _velocity = 0; // 读取一次后立即模拟停稳
            return value;
        }
    }
}
