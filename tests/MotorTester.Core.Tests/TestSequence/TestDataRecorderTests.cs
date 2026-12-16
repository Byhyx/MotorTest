using ClosedXML.Excel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class TestDataRecorderTests
{
    private static string VolumePath(string basePath, int n)
        => Path.Combine(
            Path.GetDirectoryName(basePath)!,
            $"{Path.GetFileNameWithoutExtension(basePath)}_{n}{Path.GetExtension(basePath)}");

    private static List<string> ReadXlsxRow(IXLWorksheet ws, int row)
    {
        var values = new List<string>();
        int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (int col = 1; col <= lastCol; col++)
            values.Add(ws.Cell(row, col).GetString());
        return values;
    }

    [Fact]
    public void Record_ShouldWriteRemarkColumn_AndKeepColumnAligned()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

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

            using var wb = new XLWorkbook(VolumePath(path, 1));
            var ws = wb.Worksheet(1);
            var header = ReadXlsxRow(ws, 1);
            var row = ReadXlsxRow(ws, 2);

            Assert.Equal(header.Count, row.Count);
            Assert.Equal("备注", header[^1]);
            Assert.Equal("remark-1", row[^1]);
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void Open_ShouldRespectSelectedRecordFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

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

            using var wb = new XLWorkbook(VolumePath(path, 1));
            var ws = wb.Worksheet(1);
            var header = ReadXlsxRow(ws, 1);
            var row = ReadXlsxRow(ws, 2);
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
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void Record_ShouldHandleLoadDescription_WithoutBreakingColumns()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");
        const string loadDesc = "预热,阶段A";
        const string remark = "备注内容";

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

            using var wb = new XLWorkbook(path);
            var ws = wb.Worksheet(1);
            var header = ReadXlsxRow(ws, 1);
            var row = ReadXlsxRow(ws, 2);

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
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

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

            using var wb = new XLWorkbook(path);
            var ws = wb.Worksheet(1);
            var row = ReadXlsxRow(ws, 2);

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
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);

            for (int i = 1; i <= 60; i++)
            {
                recorder.Record(
                    loop: i,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = (short)i },
                    elapsedTimeS: i);
            }

            // Auto-save should persist to the lightweight journal before Close().
            var volume1 = VolumePath(path, 1);
            Assert.True(File.Exists(volume1));
            Assert.True(File.Exists(volume1 + ".journal.csv"));
            recorder.Close();

            using var wb = new XLWorkbook(volume1);
            var ws = wb.Worksheet(1);
            Assert.Equal(61, ws.LastRowUsed()!.RowNumber()); // header + 60 rows
            Assert.False(File.Exists(volume1 + ".journal.csv"));
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void OpenExistingFile_ShouldAppendRows_WithoutRewritingHistoryInMemory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

        try
        {
            using (var recorder = new TestDataRecorder())
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 1; i <= 60; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using (var recorder = new TestDataRecorder())
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 61; i <= 65; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using var wb = new XLWorkbook(VolumePath(path, 1));
            var ws = wb.Worksheet(1);
            Assert.Equal(66, ws.LastRowUsed()!.RowNumber()); // header + 65 rows
            Assert.Equal("65", ws.Cell(66, 1).GetString());
            Assert.Equal("65", ws.Cell(66, 10).GetString());
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void Open_ShouldRecoverExistingJournal_FromPreviousRun()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

        try
        {
            var recorder = new TestDataRecorder();
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            for (int i = 1; i <= 50; i++)
            {
                recorder.Record(
                    loop: i,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = (short)i },
                    elapsedTimeS: i);
            }

            // Simulate a process crash after journal flush but before Close().
            var volume1 = VolumePath(path, 1);
            Assert.True(File.Exists(volume1 + ".journal.csv"));

            using (var nextRecorder = new TestDataRecorder())
            {
                nextRecorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                nextRecorder.Record(
                    loop: 51,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = 51 },
                    elapsedTimeS: 51);
                nextRecorder.Close();
            }

            using var wb = new XLWorkbook(volume1);
            var ws = wb.Worksheet(1);
            Assert.Equal(52, ws.LastRowUsed()!.RowNumber()); // header + 51 rows
            Assert.Equal("51", ws.Cell(52, 1).GetString());
            Assert.False(File.Exists(volume1 + ".journal.csv"));
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void Record_ShouldKeepLinkageSensorTorque_AndDropSensorTorqueColumn_WhenBothEnabled()
    {
        var path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

        try
        {
            using var recorder = new TestDataRecorder();
            recorder.Open(
                path,
                TestMode.Velocity,
                ["ActualVelocity"],
                includeLinkageTorqueColumns: true);

            recorder.Record(
                loop: 1,
                phase: "Velocity",
                data: new MotorRealtimeData { ActualVelocity = 123 },
                elapsedTimeS: 1.0,
                sequenceTorqueSetting: 10.0,
                sensorTorqueValue: 10.3,
                sensorTelemetry: new TorqueSensorReading(10.3, 200, 2.5));
            recorder.Close();

            using var wb = new XLWorkbook(path);
            var ws = wb.Worksheet(1);
            var header = ReadXlsxRow(ws, 1);
            var row = ReadXlsxRow(ws, 2);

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
}
