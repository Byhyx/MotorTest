using System.Text;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class LoadSequenceParserTests
{
    [Fact]
    public void ParseCsv_ShouldParseNewDurationHoursFormat()
    {
        var path = Path.GetTempFileName();
        try
        {
            var csv = """
                      Step,SlaveId,Register,DurationH,Value,TargetTorqueNm,Description
                      1,2,0x1E00,0.25,30,,预热
                      2,2,0x1E00,0.50,,8.0,中负载
                      """;
            File.WriteAllText(path, csv, Encoding.UTF8);

            var steps = LoadSequenceParser.ParseCsv(path);

            Assert.Equal(2, steps.Count);
            Assert.Equal(0.25, steps[0].DurationHours, 6);
            Assert.Equal((ushort)30, steps[0].Value);
            Assert.Null(steps[0].TargetTorqueNm);
            Assert.NotNull(steps[1].TargetTorqueNm);
            Assert.Equal(8.0, steps[1].TargetTorqueNm!.Value, 6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParseCsv_ShouldThrow_WhenHeaderMissingDurationH()
    {
        var path = Path.GetTempFileName();
        try
        {
            var csv = """
                      Step,SlaveId,Register,Value,Description
                      1,2,0x1E00,30,无时长
                      """;
            File.WriteAllText(path, csv, Encoding.UTF8);

            Assert.Throws<FormatException>(() => LoadSequenceParser.ParseCsv(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParseCsv_ShouldReadDescription_FromGb18030Csv()
    {
        var path = Path.GetTempFileName();
        try
        {
            var csv = """
                      Step,SlaveId,Register,DurationH,Value,TargetTorqueNm,Description
                      1,2,0x1E00,0.25,30,,预热低负载
                      """;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            File.WriteAllText(path, csv, Encoding.GetEncoding("GB18030"));

            var steps = LoadSequenceParser.ParseCsv(path);

            Assert.Single(steps);
            Assert.Equal("预热低负载", steps[0].Description);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
