using System.Text;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class TestDataRecorderPowerCycleTests
{
    [Fact]
    public void Record_ShouldWritePowerCycleModeAndTag()
    {
        var path = Path.GetTempFileName();

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { ActualVelocity = 123 },
                elapsedTimeS: 1.0,
                remark: "继电器操作前",
                recordMode: TestRecordModes.PowerCycleBefore,
                recordTag: "继电器操作前");
            recorder.Close();

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            Assert.True(lines.Length >= 2);

            var header = ParseCsvLine(lines[0]);
            var row = ParseCsvLine(lines[1]);
            Assert.Equal(header.Count, row.Count);

            int modeIndex = header.IndexOf("记录方式");
            int tagIndex = header.IndexOf("记录标签");
            int remarkIndex = header.IndexOf("备注");

            Assert.True(modeIndex >= 0);
            Assert.True(tagIndex >= 0);
            Assert.True(remarkIndex >= 0);
            Assert.Equal(TestRecordModes.PowerCycleBefore, row[modeIndex]);
            Assert.Equal("继电器操作前", row[tagIndex]);
            Assert.Equal("继电器操作前", row[remarkIndex]);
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
}
