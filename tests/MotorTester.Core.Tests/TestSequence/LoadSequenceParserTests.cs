using System.Text;
using MotorTester.Core.Protocols;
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

    [Fact]
    public void ParseCsv_ShouldParseModeAndModeParameters()
    {
        var path = Path.GetTempFileName();
        try
        {
            var csv = """
                      Step,Mode,SlaveId,Register,DurationH,Value,TargetTorqueNm,VelocityRpm,VelocityMotionMode,VelocityForwardSeconds,VelocityReverseSeconds,VelocityStopMs,PositionA,PositionB,PositionWindow,ProfileVelocity,AccelMs,DecelMs,MotorTargetTorque,MotorTorqueMaxSpeed,MotorTorqueRampMs,Description
                      1,Velocity,2,0x1E00,0.25,30,,200,Bidirectional,1.5,1.2,300,,,,,,,,,,速度步骤
                      2,Position,2,0x1E00,0.20,,8.0,,,,,,12000,-8000,80,600,200,200,,,,位置步骤
                      3,Torque,2,0x1E00,0.10,0,,,,,,,,,,,,,450,1000,180,力矩步骤
                      """;
            File.WriteAllText(path, csv, Encoding.UTF8);

            var steps = LoadSequenceParser.ParseCsv(path);

            Assert.Equal(3, steps.Count);
            Assert.Equal(TestMode.Velocity, steps[0].Mode);
            Assert.Equal(200, steps[0].VelocityRpm);
            Assert.Equal(VelocityMotionMode.Bidirectional, steps[0].VelocityMotionMode);
            Assert.Equal(1.5, steps[0].VelocityForwardSeconds);

            Assert.Equal(TestMode.Position, steps[1].Mode);
            Assert.Equal(12000, steps[1].PositionA);
            Assert.Equal(-8000, steps[1].PositionB);
            Assert.Equal(600, steps[1].ProfileVelocity);

            Assert.Equal(TestMode.Torque, steps[2].Mode);
            Assert.Equal(450, steps[2].MotorTargetTorque);
            Assert.Equal(1000, steps[2].MotorTorqueMaxSpeed);
            Assert.Equal(180, steps[2].MotorTorqueRampMs);
            Assert.Equal((ushort)0, steps[2].Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParseCsv_ShouldConvertLegacyVelocityMillisecondsColumnsToSeconds()
    {
        var path = Path.GetTempFileName();
        try
        {
            var csv = """
                      Step,Mode,SlaveId,Register,DurationH,Value,VelocityRpm,VelocityMotionMode,VelocityForwardMs,VelocityReverseMs,VelocityStopMs,Description
                      1,Velocity,2,0x1E00,0.25,30,200,Bidirectional,1500,1200,300,旧毫秒列
                      """;
            File.WriteAllText(path, csv, Encoding.UTF8);

            var steps = LoadSequenceParser.ParseCsv(path);

            Assert.Single(steps);
            Assert.Equal(1.5, steps[0].VelocityForwardSeconds);
            Assert.Equal(1.2, steps[0].VelocityReverseSeconds);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveCsv_ShouldExportFileThatCanBeParsed()
    {
        var path = Path.GetTempFileName();
        try
        {
            var source = new List<LoadSequenceStep>
            {
                new()
                {
                    StepIndex = 1,
                    Mode = TestMode.Velocity,
                    SlaveId = 2,
                    Register = 0x1E00,
                    DurationHours = 0.25,
                    Value = 30,
                    Description = "速度阶段,预热",
                    VelocityRpm = 200,
                    VelocityMotionMode = VelocityMotionMode.Bidirectional,
                    VelocityForwardSeconds = 1.5,
                    VelocityReverseSeconds = 1.2,
                    VelocityStopMs = 300,
                    VelocityAccelMs = 220,
                    VelocityDecelMs = 220,
                },
                new()
                {
                    StepIndex = 2,
                    Mode = TestMode.Position,
                    SlaveId = 2,
                    Register = 0x1E00,
                    DurationHours = 0.1,
                    Value = 0,
                    TargetTorqueNm = 8.5,
                    Description = "位置阶段",
                    PositionA = 10000,
                    PositionB = -10000,
                    PositionWindow = 80,
                    ProfileVelocity = 600,
                    AccelMs = 200,
                    DecelMs = 200,
                }
            };

            LoadSequenceParser.SaveCsv(path, source);
            var parsed = LoadSequenceParser.ParseCsv(path);

            Assert.Equal(2, parsed.Count);
            Assert.Equal(TestMode.Velocity, parsed[0].Mode);
            Assert.Equal((ushort)0x1E00, parsed[0].Register);
            Assert.Equal("速度阶段,预热", parsed[0].Description);
            Assert.Equal(220, parsed[0].VelocityAccelMs);

            Assert.Equal(TestMode.Position, parsed[1].Mode);
            Assert.Equal(8.5, parsed[1].TargetTorqueNm!.Value, 6);
            Assert.Equal(10000, parsed[1].PositionA);
            Assert.Equal(-10000, parsed[1].PositionB);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveCsv_ShouldFormatDurationHTo4DecimalPlaces()
    {
        var path = Path.GetTempFileName();
        try
        {
            var source = new List<LoadSequenceStep>
            {
                new()
                {
                    StepIndex = 1,
                    SlaveId = 2,
                    Register = 0x1E00,
                    DurationHours = 0.123456,
                    Value = 10,
                }
            };

            LoadSequenceParser.SaveCsv(path, source);
            var lines = File.ReadAllLines(path, Encoding.UTF8);
            var columns = lines[1].Split(',');

            Assert.Equal("0.1235", columns[4]);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
