using MotorTester.Core.Abstractions;
using MotorTester.Core.Trend;

namespace MotorTester.Core.Tests.Trend;

/// <summary>
/// 趋势图渲染性能对比基准测试。
/// 聚焦测量核心操作的执行时间，对比旧/新方案的关键差异。
/// </summary>
public class TrendRenderBenchmark
{
    private const int MaxPoints = 800;
    private const int BufferCapacity = 5000;
    private const int Iterations = 1000;

    /// <summary>
    /// 模拟数据填充 RingBuffer
    /// </summary>
    private static TrendDataBuffer CreateBuffer(int totalPoints)
    {
        var buffer = new TrendDataBuffer();
        var baseTime = DateTime.UtcNow;
        for (int i = 0; i < totalPoints; i++)
        {
            var time = baseTime.AddMilliseconds(i * 12.5);
            buffer.AddBatch(time, new MotorRealtimeData
            {
                ActualVelocity = (short)(100 + Math.Sin(i * 0.1) * 50),
                AbsolutePosition = i * 100,
                ActualTorque = (short)(50 + Math.Cos(i * 0.05) * 20),
                ActualCurrent = (short)(30 + Math.Sin(i * 0.2) * 10),
                BusVoltage = (ushort)(48 + Math.Sin(i * 0.02) * 2),
                CoilTemperature = (ushort)(40 + Math.Sin(i * 0.01) * 5),
                ModuleTemperature = (ushort)(45 + Math.Cos(i * 0.015) * 5),
                Encoder2Position = (uint)(i * 1000),
                UserPosition = i * 100,
            });
        }
        return buffer;
    }

    // ── RingBuffer 读取性能 ─────────────────────────────────────

    [Fact]
    public void RingBuffer_ReadPerformance()
    {
        var buffer = CreateBuffer(BufferCapacity);
        var snapBuf = new TrendPoint[MaxPoints];

        long total = 0;
        for (int i = 0; i < Iterations; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int filled = buffer.GetRecentSnapshotInto(TrendChannel.Speed, MaxPoints, snapBuf);
            sw.Stop();
            total += sw.ElapsedTicks;
            Assert.Equal(MaxPoints, filled);
        }

        double avgUs = (double)total / System.Diagnostics.Stopwatch.Frequency * 1_000_000 / Iterations;
        Console.WriteLine($"RingBuffer.GetRecentSnapshotInto(read {MaxPoints}pts, {Iterations}iters): avg {avgUs:F3}us");
    }

    // ── List<T>.RemoveRange vs Clear+AddRange ──────────────────

    [Fact]
    public void RemoveRangeVsClearAddRange()
    {
        // 模拟 FrameTrend 场景：series 已满5000点，每批新增不同数量点
        int[] batchSizes = [10, 50, 200];

        foreach (int batchSize in batchSizes)
        {
            long removeRangeTicks = 0;
            long fullRebuildTicks = 0;

            // ── RemoveRange(0, N) + AddRange ──
            for (int iter = 0; iter < Iterations; iter++)
            {
                var series = new List<double>(BufferCapacity);
                for (int i = 0; i < BufferCapacity; i++)
                    series.Add(Math.Sin(i * 0.01) * 100);

                var newPts = new List<double>(batchSize);
                for (int i = 0; i < batchSize; i++)
                    newPts.Add(Math.Sin((BufferCapacity + i) * 0.01) * 100);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                int removeCount = series.Count + newPts.Count - MaxPoints; // 模拟满5000截断到800
                series.RemoveRange(0, removeCount);
                series.AddRange(newPts);
                sw.Stop();
                removeRangeTicks += sw.ElapsedTicks;
            }

            // ── Clear + AddRange(combined) ──
            for (int iter = 0; iter < Iterations; iter++)
            {
                var series = new List<double>(BufferCapacity);
                for (int i = 0; i < BufferCapacity; i++)
                    series.Add(Math.Sin(i * 0.01) * 100);

                var newPts = new List<double>(batchSize);
                for (int i = 0; i < batchSize; i++)
                    newPts.Add(Math.Sin((BufferCapacity + i) * 0.01) * 100);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                int keepFromOld = Math.Max(0, MaxPoints - newPts.Count);
                var combined = new List<double>(MaxPoints);
                if (keepFromOld > 0)
                {
                    int oldStart = series.Count - keepFromOld;
                    for (int i = oldStart; i < series.Count; i++)
                        combined.Add(series[i]);
                }
                int ptsStart = Math.Max(0, newPts.Count - (MaxPoints - keepFromOld));
                for (int i = ptsStart; i < newPts.Count; i++)
                    combined.Add(newPts[i]);

                series.Clear();
                series.AddRange(combined);
                sw.Stop();
                fullRebuildTicks += sw.ElapsedTicks;
            }

            double removeRangeMs = (double)removeRangeTicks / System.Diagnostics.Stopwatch.Frequency * 1000;
            double fullRebuildMs = (double)fullRebuildTicks / System.Diagnostics.Stopwatch.Frequency * 1000;

            Console.WriteLine(
                $"\n batch={batchSize}, {Iterations} iters:\n" +
                $"   RemoveRange: {removeRangeMs:F4}ms (avg {(removeRangeMs / Iterations * 1000):F3}us)\n" +
                $"   FullRebuild:    {fullRebuildMs:F4}ms (avg {(fullRebuildMs / Iterations * 1000):F3}us)\n" +
                $"   Diff:        {(removeRangeMs > 0 ? $"{((fullRebuildMs - removeRangeMs) / removeRangeMs * 100):+0.0;-0.0}%" : "N/A")}");
        }
    }

    // ── 新方案稳态模拟：每帧+4点，追踪已消费，按需重绘 ──────────

    [Fact]
    public void NewScheme_SteadyState_CostPerFrame()
    {
        // 模拟实际运行场景：buffer满5000，每帧采集4个新点，渲染800点
        var buffer = CreateBuffer(BufferCapacity);

        var seriesPoints = new List<TrendPoint>();
        int totalNewPointsAdded = 0;

        // 预热：第一次读取800点
        int take = Math.Min(MaxPoints, BufferCapacity);
        var snapBuf = new TrendPoint[take];
        int filled = buffer.GetRecentSnapshotInto(TrendChannel.Speed, take, snapBuf);
        for (int i = 0; i < filled; i++)
            seriesPoints.Add(snapBuf[i]);

        long totalFrameTicks = 0;
        int framesWithData = 0;
        int framesSkipped = 0;

        for (int frame = 0; frame < 200; frame++)
        {
            // 模拟每帧有4个新数据到达（50ms采样周期，4路TPDO）
            var ts = DateTime.UtcNow;
            for (int p = 0; p < 4; p++)
            {
                buffer.AddBatch(ts.AddMilliseconds(p * 0.1), new MotorRealtimeData
                {
                    ActualVelocity = (short)(100 + Math.Sin(totalNewPointsAdded) * 50)
                });
                totalNewPointsAdded++;
            }

            // 最终实现：始终读取最新 displayCount 点，对比最后一点检测变化
            int bufferCount = buffer.Count(TrendChannel.Speed);
            int displayCount = Math.Min(MaxPoints, bufferCount);
            if (displayCount <= 0) { framesSkipped++; continue; }

            var snapBuf2 = new TrendPoint[displayCount];
            int filled2 = buffer.GetRecentSnapshotInto(TrendChannel.Speed, displayCount, snapBuf2);
            if (filled2 == 0) { framesSkipped++; continue; }

            // 比对最后一点检测数据变化
            bool dataChanged = seriesPoints.Count != filled2;
            if (!dataChanged)
            {
                int last = filled2 - 1;
                dataChanged = Math.Abs(seriesPoints[last].Time.Ticks - snapBuf2[last].Time.Ticks) > 1
                              || Math.Abs(seriesPoints[last].Value - snapBuf2[last].Value) > 1e-10;
            }

            if (!dataChanged) { framesSkipped++; continue; }

            framesWithData++;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            var newPts = new List<TrendPoint>(filled2);
            for (int i = 0; i < filled2; i++)
                newPts.Add(snapBuf2[i]);

            seriesPoints.Clear();
            seriesPoints.AddRange(newPts);

            sw.Stop();
            totalFrameTicks += sw.ElapsedTicks;
        }

        double avgUs = totalFrameTicks > 0
            ? (double)totalFrameTicks / System.Diagnostics.Stopwatch.Frequency * 1_000_000 / framesWithData
            : 0;

        Console.WriteLine(
            $"\n=== SteadyState benchmark ===\n" +
            $" avg data path per frame: {avgUs:F3}us");
    }
}
