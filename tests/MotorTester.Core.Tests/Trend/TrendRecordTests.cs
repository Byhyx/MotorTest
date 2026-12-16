using MotorTester.Core.Abstractions;
using MotorTester.Core.Trend;

namespace MotorTester.Core.Tests.Trend;

public sealed class TrendRecordTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);

    private static MotorRealtimeData MakeData(int seed) => new()
    {
        ActualVelocity = (short)(seed * 10),
        AbsolutePosition = seed * 1000,
        ActualTorque = (short)(seed * 5),
        ActualCurrent = (short)(seed * 3),
        BusVoltage = (ushort)(48 + seed),
        CoilTemperature = (ushort)(40 + seed),
        ModuleTemperature = (ushort)(45 + seed),
        Encoder2Position = (uint)(seed * 7),
        UserPosition = seed * 100,
    };

    private static TrendRecord Complete(
        TrendRecordCapture capture,
        string name = "测试记录",
        bool isAuto = false,
        IReadOnlyDictionary<string, string>? metadata = null,
        IReadOnlyDictionary<string, string>? snapshot = null) =>
        capture.Complete(
            name,
            isAuto,
            metadata ?? new Dictionary<string, string>(),
            snapshot ?? new Dictionary<string, string>());

    [Fact]
    public void Append_RecordsAllNineChannels_WithExpectedValuesAndTimes()
    {
        var capture = new TrendRecordCapture();
        capture.Append(T0, MakeData(1));
        capture.Append(T0.AddMilliseconds(10), MakeData(2));

        var record = Complete(capture);

        Assert.Equal(2, record.SampleCount);
        Assert.Equal(new double[] { 10, 20 }, record.GetChannel(TrendChannel.Speed).Select(p => p.Value));
        Assert.Equal(new double[] { 1000, 2000 }, record.GetChannel(TrendChannel.AbsPosition).Select(p => p.Value));
        Assert.Equal(new double[] { 5, 10 }, record.GetChannel(TrendChannel.Torque).Select(p => p.Value));
        Assert.Equal(new double[] { 0.3, 0.6 }, record.GetChannel(TrendChannel.Current).Select(p => p.Value));
        Assert.Equal(new double[] { 49, 50 }, record.GetChannel(TrendChannel.Voltage).Select(p => p.Value));
        Assert.Equal(new double[] { 41, 42 }, record.GetChannel(TrendChannel.CoilTemp).Select(p => p.Value));
        Assert.Equal(new double[] { 46, 47 }, record.GetChannel(TrendChannel.ModuleTemp).Select(p => p.Value));
        Assert.Equal(new double[] { 7, 14 }, record.GetChannel(TrendChannel.Encoder2).Select(p => p.Value));
        Assert.Equal(new double[] { 100, 200 }, record.GetChannel(TrendChannel.UserPosition).Select(p => p.Value));

        Assert.Equal(new[] { T0, T0.AddMilliseconds(10) },
            record.GetChannel(TrendChannel.Speed).Select(p => p.Time));
    }

    [Fact]
    public void StartTimeEndTimeDuration_ComeFromFirstAndLastSamples()
    {
        var capture = new TrendRecordCapture();
        capture.Append(T0, MakeData(1));
        capture.Append(T0.AddMilliseconds(250), MakeData(2));

        var record = Complete(capture);

        Assert.Equal(T0, record.StartTime);
        Assert.Equal(T0.AddMilliseconds(250), record.EndTime);
        Assert.Equal(TimeSpan.FromMilliseconds(250), record.Duration);
    }

    [Fact]
    public void NoSamples_StartAndEndFallBackToCaptureCreationTime()
    {
        var before = DateTime.UtcNow;
        var capture = new TrendRecordCapture();
        var after = DateTime.UtcNow;

        var record = Complete(capture);

        Assert.Equal(0, record.SampleCount);
        Assert.Equal(record.StartTime, record.EndTime);
        Assert.Equal(TimeSpan.Zero, record.Duration);
        Assert.InRange(record.StartTime, before, after);
    }

    [Fact]
    public void Complete_FreezesData_AndIgnoresSubsequentAppends()
    {
        var capture = new TrendRecordCapture();
        capture.Append(T0, MakeData(1));

        var record = capture.Complete("快照", true,
            new Dictionary<string, string>(), new Dictionary<string, string>());

        capture.Append(T0.AddMilliseconds(10), MakeData(2));
        capture.Append(T0.AddMilliseconds(20), MakeData(3));

        Assert.True(capture.IsCompleted);
        Assert.Equal(1, capture.SampleCount);
        Assert.Equal(1, record.SampleCount);
        Assert.Single(record.GetChannel(TrendChannel.Speed));

        // 重复 Complete 返回首次冻结的实例，名称/标记以首次为准
        var second = capture.Complete("另一个名字", false,
            new Dictionary<string, string>(), new Dictionary<string, string>());
        Assert.Same(record, second);
        Assert.Equal("快照", record.Name);
        Assert.True(record.IsAuto);
    }

    [Fact]
    public void CapacityReached_StopsAppending_AndEventFiresOnlyOnce()
    {
        var capture = new TrendRecordCapture(capacity: 3);
        int fired = 0;
        capture.CapacityReached += () => Interlocked.Increment(ref fired);

        for (int i = 0; i < 5; i++)
            capture.Append(T0.AddMilliseconds(i), MakeData(i + 1));

        Assert.Equal(1, fired);
        Assert.True(capture.Truncated);
        Assert.Equal(3, capture.SampleCount);

        var record = Complete(capture);
        Assert.True(record.Truncated);
        Assert.Equal(3, record.SampleCount);
        Assert.Equal(new double[] { 10, 20, 30 },
            record.GetChannel(TrendChannel.Speed).Select(p => p.Value));

        // 截断后再追加：数据忽略、事件不再触发
        capture.Append(T0.AddMilliseconds(99), MakeData(9));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void MetadataAndParameterSnapshot_AreStoredAsCopies()
    {
        var capture = new TrendRecordCapture();
        capture.Append(T0, MakeData(1));

        var metadata = new Dictionary<string, string> { ["node"] = "1", ["mode"] = "位置" };
        var snapshot = new Dictionary<string, string> { ["0x2011"] = "100", ["0x2012"] = "200" };

        var record = Complete(capture, "带元数据", true, metadata, snapshot);

        // 冻结后修改源字典不影响记录
        metadata["node"] = "changed";
        snapshot["0x2011"] = "999";

        Assert.Equal("1", record.Metadata["node"]);
        Assert.Equal("位置", record.Metadata["mode"]);
        Assert.Equal("100", record.ParameterSnapshot["0x2011"]);
        Assert.Equal("200", record.ParameterSnapshot["0x2012"]);
    }

    [Fact]
    public void FirstSampleTime_TracksFirstAppend_AndMatchesRecordStartTime()
    {
        var capture = new TrendRecordCapture();
        Assert.Null(capture.FirstSampleTime);

        capture.Append(T0, MakeData(1));
        capture.Append(T0.AddMilliseconds(10), MakeData(2));

        Assert.Equal(T0, capture.FirstSampleTime);

        var record = Complete(capture);
        Assert.Equal(record.StartTime, capture.FirstSampleTime);
    }

    [Fact]
    public void GetChannel_ReturnsFrozenListMatchingSampleCount_ForAllNineChannels()
    {
        var capture = new TrendRecordCapture();
        for (int i = 0; i < 4; i++)
            capture.Append(T0.AddMilliseconds(i), MakeData(i + 1));

        var record = Complete(capture);

        var channels = Enum.GetValues<TrendChannel>();
        Assert.Equal(9, channels.Length);
        foreach (TrendChannel channel in channels)
        {
            var points = record.GetChannel(channel);
            Assert.Equal(4, points.Count);
            Assert.Equal(T0, points[0].Time);
        }
    }
}
