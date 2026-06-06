using ClosedXML.Excel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class TestDataRecorderPowerCycleTests
{
    [Fact]
    public void Record_ShouldWritePowerCycleModeAndTag()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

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

            using var wb = new XLWorkbook(path);
            var ws = wb.Worksheet(1);
            var header = ReadXlsxRow(ws, 1);
            var row = ReadXlsxRow(ws, 2);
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

    private static List<string> ReadXlsxRow(IXLWorksheet ws, int row)
    {
        var values = new List<string>();
        int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (int col = 1; col <= lastCol; col++)
            values.Add(ws.Cell(row, col).GetString());
        return values;
    }
}
