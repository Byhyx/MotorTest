using MotorTester.Core.Abstractions;
using MotorTester.Core.Trend;

namespace MotorTester.Core.Tests.Trend;

public sealed class TrendRenderBehaviorTests
{
    private const int BufferCapacity = 5000;
    private const int MaxPoints = 800;

    [Fact]
    public void FullRingBuffer_AdvancesVisibleWindow_WhenCountNoLongerGrows()
    {
        var baseTime = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var buffer = CreateFilledBuffer(baseTime, BufferCapacity);
        var state = new RenderState();

        var first = Render(buffer, state);

        Assert.True(first.DataChanged);
        Assert.Equal(MaxPoints, state.Points.Count);
        Assert.Equal(baseTime.AddMilliseconds(4200), state.Points[0].Time);
        Assert.Equal(baseTime.AddMilliseconds(4999), state.Points[^1].Time);

        AddSamples(buffer, baseTime, BufferCapacity, 10);

        var second = Render(buffer, state);

        Assert.True(second.DataChanged);
        Assert.Equal(MaxPoints, state.Points.Count);
        Assert.Equal(baseTime.AddMilliseconds(4210), state.Points[0].Time);
        Assert.Equal(baseTime.AddMilliseconds(5009), state.Points[^1].Time);
    }

    [Fact]
    public void ClearBuffer_RemovesPreviouslyRenderedPoints()
    {
        var buffer = CreateFilledBuffer(DateTime.UtcNow, 1000);
        var state = new RenderState();

        Render(buffer, state);
        Assert.NotEmpty(state.Points);

        buffer.Clear();
        var result = Render(buffer, state);

        Assert.True(result.DataChanged);
        Assert.Empty(state.Points);
    }

    [Fact]
    public void HiddenChannel_RemovesPreviouslyRenderedPointsAndStats()
    {
        var buffer = CreateFilledBuffer(DateTime.UtcNow, 1000);
        var state = new RenderState { IsVisible = true, StatText = "CH1(右) max 1.00  min 0.00" };

        Render(buffer, state);
        Assert.NotEmpty(state.Points);

        state.IsVisible = false;
        var result = Render(buffer, state);

        Assert.True(result.DataChanged);
        Assert.Empty(state.Points);
        Assert.Equal(string.Empty, state.StatText);
    }

    [Fact]
    public void UnchangedData_DoesNotRebuildRenderedPoints()
    {
        var buffer = CreateFilledBuffer(DateTime.UtcNow, 1000);
        var state = new RenderState();

        Render(buffer, state);
        var snapshot = state.Points.ToArray();

        var result = Render(buffer, state);

        Assert.False(result.DataChanged);
        Assert.Equal(snapshot, state.Points);
    }

    private static TrendDataBuffer CreateFilledBuffer(DateTime baseTime, int totalPoints)
    {
        var buffer = new TrendDataBuffer();
        AddSamples(buffer, baseTime, 0, totalPoints);
        return buffer;
    }

    private static void AddSamples(TrendDataBuffer buffer, DateTime baseTime, int startIndex, int count)
    {
        for (int i = startIndex; i < startIndex + count; i++)
        {
            buffer.AddBatch(baseTime.AddMilliseconds(i), new MotorRealtimeData
            {
                ActualVelocity = (short)(i % short.MaxValue),
                AbsolutePosition = i,
                ActualTorque = (short)(i % 1000),
                ActualCurrent = (short)(i % 100),
                BusVoltage = 48,
                CoilTemperature = 40,
                ModuleTemperature = 45,
                Encoder2Position = (uint)i,
                UserPosition = i,
            });
        }
    }

    private static RenderResult Render(
        TrendDataBuffer buffer,
        RenderState state,
        TrendChannel channel = TrendChannel.Speed,
        int maxPoints = MaxPoints)
    {
        bool anyDataChanged = false;

        if (!state.IsVisible)
        {
            if (state.Points.Count > 0)
            {
                state.Points.Clear();
                anyDataChanged = true;
            }

            state.StatText = string.Empty;
            return new RenderResult(anyDataChanged);
        }

        int bufferCount = buffer.Count(channel);
        if (bufferCount == 0)
        {
            if (state.Points.Count > 0)
            {
                state.Points.Clear();
                anyDataChanged = true;
            }

            state.StatText = string.Empty;
            return new RenderResult(anyDataChanged);
        }

        int displayCount = Math.Min(maxPoints, bufferCount);
        var snapBuf = new TrendPoint[displayCount];
        int filled = buffer.GetRecentSnapshotInto(channel, displayCount, snapBuf);
        if (filled == 0)
            return new RenderResult(anyDataChanged);

        bool dataChanged = state.Points.Count != filled;
        if (!dataChanged)
        {
            int last = filled - 1;
            var lastPoint = state.Points[last];
            dataChanged = Math.Abs(lastPoint.Time.Ticks - snapBuf[last].Time.Ticks) > 1
                          || Math.Abs(lastPoint.Value - snapBuf[last].Value) > 1e-10;
        }

        if (!dataChanged)
            return new RenderResult(false);

        state.Points.Clear();
        state.Points.AddRange(snapBuf.Take(filled));
        return new RenderResult(true);
    }

    private sealed class RenderState
    {
        public bool IsVisible { get; set; } = true;
        public string StatText { get; set; } = string.Empty;
        public List<TrendPoint> Points { get; } = new();
    }

    private readonly record struct RenderResult(bool DataChanged);
}
