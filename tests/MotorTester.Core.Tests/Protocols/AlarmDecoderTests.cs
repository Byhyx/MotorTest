using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Protocols;

public sealed class AlarmDecoderTests
{
    private static void LoadSampleTable(string path)
    {
        File.WriteAllLines(path, ["序号,报警内容", "0,无报警", "32,NTC2温度报警（模块）"]);
        AlarmDecoder.LoadFromCsv(path);
    }

    [Fact]
    public void Decode_WhenIndexMapped_ReturnsDecimalIndex()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alarm_{Guid.NewGuid():N}.csv");
        try
        {
            LoadSampleTable(path);

            // NaN 编码：0xFF800000 | 0x20 → 索引 32
            Assert.Equal("32", AlarmDecoder.Decode(0xFF800020));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Decode_WhenIndexNotMapped_ReturnsHexIndex()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alarm_{Guid.NewGuid():N}.csv");
        try
        {
            LoadSampleTable(path);

            Assert.Equal("0x21", AlarmDecoder.Decode(0xFF800021));
            Assert.Equal("0x302", AlarmDecoder.Decode(770));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Decode_WhenCodeIsZero_ReturnsNoAlarm()
    {
        Assert.Equal("无", AlarmDecoder.Decode(0));
    }
}
