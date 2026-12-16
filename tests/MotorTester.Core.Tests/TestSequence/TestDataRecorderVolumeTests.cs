using ClosedXML.Excel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests.TestSequence;

public class TestDataRecorderVolumeTests
{
    private static string NextPath()
        => Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.xlsx");

    private static string VolumePath(string basePath, int n)
        => Path.Combine(
            Path.GetDirectoryName(basePath)!,
            $"{Path.GetFileNameWithoutExtension(basePath)}_{n}{Path.GetExtension(basePath)}");

    [Fact]
    public void RecordBeyondLimit_ShouldCreateNextVolume()
    {
        var path = NextPath();

        try
        {
            using var recorder = new TestDataRecorder(maxRowsPerFile: 10);
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            for (int i = 1; i <= 15; i++)
            {
                recorder.Record(
                    loop: i,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = (short)i },
                    elapsedTimeS: i);
            }
            recorder.Close();

            Assert.True(File.Exists(VolumePath(path, 1)));
            Assert.True(File.Exists(VolumePath(path, 2)), "记录超过分卷上限后应自动生成 _2 分卷");

            using var wb1 = new XLWorkbook(VolumePath(path, 1));
            var ws1 = wb1.Worksheet(1);
            Assert.Equal(11, ws1.LastRowUsed()!.RowNumber()); // 表头 + 10 行
            Assert.Equal("10", ws1.Cell(11, 1).GetString());

            using var wb2 = new XLWorkbook(VolumePath(path, 2));
            var ws2 = wb2.Worksheet(1);
            Assert.Equal(6, ws2.LastRowUsed()!.RowNumber()); // 表头 + 5 行
            Assert.Equal("11", ws2.Cell(2, 1).GetString());  // 序号跨分卷连续
            Assert.Equal("15", ws2.Cell(6, 1).GetString());
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void OpenWithFullVolume_ShouldAppendToNewVolume()
    {
        var path = NextPath();

        try
        {
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 1; i <= 10; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 11; i <= 12; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            Assert.True(File.Exists(VolumePath(path, 2)), "已满分卷重新打开后应滚动到新分卷");

            using var wb1 = new XLWorkbook(VolumePath(path, 1));
            Assert.Equal(11, wb1.Worksheet(1).LastRowUsed()!.RowNumber());

            using var wb2 = new XLWorkbook(VolumePath(path, 2));
            var ws2 = wb2.Worksheet(1);
            Assert.Equal(3, ws2.LastRowUsed()!.RowNumber()); // 表头 + 2 行
            Assert.Equal("11", ws2.Cell(2, 1).GetString());
            Assert.Equal("12", ws2.Cell(3, 1).GetString());
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void Reopen_ShouldContinueFromLastVolume()
    {
        var path = NextPath();

        try
        {
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 1; i <= 15; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 16; i <= 17; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using var wb2 = new XLWorkbook(VolumePath(path, 2));
            var ws2 = wb2.Worksheet(1);
            Assert.Equal(8, ws2.LastRowUsed()!.RowNumber()); // 表头 + 7 行
            Assert.Equal("17", ws2.Cell(8, 1).GetString());
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void OpenSelectingVolumeFile_ShouldContinueSeries()
    {
        var path = NextPath();

        try
        {
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 1; i <= 15; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            // 用户选择实际存在的分卷文件打开，应续接同一系列。
            var volume1 = VolumePath(path, 1);
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(volume1, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 16; i <= 17; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using var wb2 = new XLWorkbook(VolumePath(path, 2));
            var ws2 = wb2.Worksheet(1);
            Assert.Equal(8, ws2.LastRowUsed()!.RowNumber()); // 表头 + 7 行
            Assert.Equal("17", ws2.Cell(8, 1).GetString());
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(path);
        }
    }

    [Fact]
    public void UserNamedFileEndingWithNumber_ShouldNotBeConfusedWithVolume()
    {
        // 用户命名本身以 _1 结尾，如 "耐久测试_20260817_1.xlsx"
        var temp = Path.Combine(Path.GetTempPath(), $"v_{Guid.NewGuid():N}_1");
        var userNamed = temp + ".xlsx";
        var volume1 = temp + "_1.xlsx";

        try
        {
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(userNamed, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 1; i <= 5; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            Assert.True(File.Exists(volume1), "用户命名文件的分卷应从 _1 开始");

            // 重新打开实际存在的分卷文件，应续接原系列，而非另起新系列。
            using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
            {
                recorder.Open(volume1, TestMode.Velocity, ["ActualVelocity"]);
                for (int i = 6; i <= 7; i++)
                {
                    recorder.Record(
                        loop: i,
                        phase: "Velocity",
                        data: new MotorRealtimeData { ActualVelocity = (short)i },
                        elapsedTimeS: i);
                }
                recorder.Close();
            }

            using var wb = new XLWorkbook(volume1);
            var ws = wb.Worksheet(1);
            Assert.Equal(8, ws.LastRowUsed()!.RowNumber()); // 表头 + 7 行
            Assert.Equal("7", ws.Cell(8, 1).GetString());

            // 不应产生分卷的分卷（userNamed_1_1.xlsx）
            Assert.False(File.Exists(temp + "_1_1.xlsx"));
        }
        finally
        {
            TestDataRecorder.DeleteVolumeSeries(userNamed);
        }
    }

    [Fact]
    public void DeleteVolumeSeries_ShouldRemoveAllVolumes()
    {
        var path = NextPath();

        using (var recorder = new TestDataRecorder(maxRowsPerFile: 10))
        {
            recorder.Open(path, TestMode.Velocity, ["ActualVelocity"]);
            for (int i = 1; i <= 15; i++)
            {
                recorder.Record(
                    loop: i,
                    phase: "Velocity",
                    data: new MotorRealtimeData { ActualVelocity = (short)i },
                    elapsedTimeS: i);
            }
            recorder.Close();
        }

        Assert.True(File.Exists(VolumePath(path, 1)));
        Assert.True(File.Exists(VolumePath(path, 2)));

        TestDataRecorder.DeleteVolumeSeries(path);

        Assert.False(File.Exists(VolumePath(path, 1)));
        Assert.False(File.Exists(VolumePath(path, 2)));
        Assert.False(File.Exists(path + ".journal.csv"));
    }
}
