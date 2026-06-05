using System.Text;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class TestDataRecorderTests
{
    [Fact]
    public void Record_ShouldWriteRemarkColumn_AndKeepColumnAligned()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity);
            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { Timestamp = new DateTime(2026, 1, 1, 0, 0, 0) },
                elapsedTimeS: 1.2,
                remark: "remark-1");
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.True(lines.Length >= 2);

            var header = ParseCsvLine(lines[0]);
            var row = ParseCsvLine(lines[1]);

            Assert.Equal(header.Count, row.Count);
            Assert.Equal("备注", header[^1]);
            Assert.Equal("remark-1", row[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Open_ShouldRespectSelectedRecordFields()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Position, ["ActualVelocity", "BusVoltage"]);
            recorder.Record(
                loop: 2,
                phase: "Position",
                data: new MotorRealtimeData
                {
                    ActualVelocity = 300,
                    BusVoltage = 48,
                    ActualTorque = 999
                },
                elapsedTimeS: 3.4);
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.True(lines.Length >= 2);

            var header = ParseCsvLine(lines[0]);
            var row = ParseCsvLine(lines[1]);
            Assert.Equal(header.Count, row.Count);

            var velocityName = TestDataRecorder.FieldDisplayNames["ActualVelocity"];
            var voltageName = TestDataRecorder.FieldDisplayNames["BusVoltage"];
            var torqueName = TestDataRecorder.FieldDisplayNames["ActualTorque"];

            int velocityIndex = header.IndexOf(velocityName);
            int voltageIndex = header.IndexOf(voltageName);

            Assert.True(velocityIndex >= 0);
            Assert.True(voltageIndex >= 0);
            Assert.DoesNotContain(torqueName, header);

            Assert.Equal("300", row[velocityIndex]);
            Assert.Equal("48", row[voltageIndex]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Record_ShouldEscapeLoadDescription_WithoutBreakingColumns()
    {
        var path = Path.GetTempFileName();
        const string loadDesc = "预热,阶段\"A\"";
        const string remark = "备注,包含逗号";

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { ActualVelocity = 100 },
                elapsedTimeS: 2.0,
                loadStep: 3,
                loadDesc: loadDesc,
                remark: remark);
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.True(lines.Length >= 2);

            var header = ParseCsvLine(lines[0]);
            var row = ParseCsvLine(lines[1]);

            Assert.Equal(header.Count, row.Count);
            Assert.Equal(loadDesc, row[6]);
            Assert.Equal(remark, row[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Record_ShouldTrimBomPrefix_FromLoadDescription()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { ActualVelocity = 10 },
                elapsedTimeS: 0.5,
                loadDesc: "\uFEFF负载描述");
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            var row = ParseCsvLine(lines[1]);

            Assert.Equal("负载描述", row[6]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Record_ShouldFlushByBatch_WithoutClose()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);

            for (int i = 1; i <= 10; i++)
            {
                recorder.Record(
                    loop: i,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = (short)i },
                    elapsedTimeS: i);
            }

            // Should be flushed at batch boundary (10 rows) even before Close().
            var lines = ReadAllLinesWhileWriterOpen(path);
            Assert.True(lines.Length >= 11); // header + 10 rows
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Record_ShouldKeepLinkageSensorTorque_AndDropSensorTorqueColumn_WhenBothEnabled()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(
                path,
                TestMode.Velocity,
                ["ActualVelocity"],
                includeLinkageTorqueColumns: true,
                includeSensorColumns: true);

            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { ActualVelocity = 123 },
                elapsedTimeS: 1.0,
                sequenceTorqueSetting: 10.0,
                sensorTorqueValue: 10.3,
                sensorTelemetry: new TorqueSensorReading(10.3, 200, 2.5));
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            var header = ParseCsvLine(lines[0]);
            var row = ParseCsvLine(lines[1]);

            Assert.Equal(header.Count, row.Count);
            Assert.DoesNotContain("SensorTorque", header);
            Assert.Contains("扭矩传感器扭矩值", header);

            int torqueIdx = header.IndexOf("扭矩传感器扭矩值");
            Assert.True(torqueIdx >= 0);
            Assert.Equal("10.300", row[torqueIdx]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Open_ShouldContinueRecordIndexAndElapsedTime_WhenAppending()
    {
        var path = Path.GetTempFileName();

        try
        {
            using (var recorder = new TestDataRecorder())
            {
                recorder.Open(path, recordFields: ["ActualVelocity"]);
                recorder.Record(1, "Velocity", MotorRealtimeData.Empty, elapsedTimeS: 1.0);
            }

            using (var recorder = new TestDataRecorder())
            {
                recorder.Open(path, recordFields: ["ActualVelocity"]);
                recorder.Record(2, "Velocity", MotorRealtimeData.Empty, elapsedTimeS: 2.5);
            }

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.Equal(3, lines.Length);

            var first = ParseCsvLine(lines[1]);
            var second = ParseCsvLine(lines[2]);
            Assert.Equal("1", first[0]);
            Assert.Equal("1.0", first[2]);
            Assert.Equal("2", second[0]);
            Assert.Equal("3.5", second[2]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                    continue;
                }

                inQuotes = !inQuotes;
                continue;
            }

            if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        fields.Add(current.ToString());
        return fields;
    }

    private static string[] ReadAllLinesWhileWriterOpen(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
            lines.Add(line);

        return [.. lines];
    }
}
