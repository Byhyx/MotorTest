using System.Globalization;
using System.Text;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 测试过程数据记录器 — 实时追加写入 CSV
/// 字段根据模式变化
/// </summary>
public sealed class TestDataRecorder : IDisposable
{
    private StreamWriter? _writer;
    private bool _disposed;
    private int _recordIndex;
    private double _elapsedTimeS;
    private TestMode _mode = TestMode.Velocity;

    public bool IsOpen => _writer is not null;

    public void Open(string filePath, TestMode mode = TestMode.Velocity)
    {
        Close();
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _writer = new StreamWriter(filePath, append: false, Encoding.UTF8) { AutoFlush = false };

        // 根据模式设置不同的列名
        string cmdHeader = mode switch
        {
            TestMode.Velocity => "速度命令",
            TestMode.Position => "位置命令",
            TestMode.Torque => "转矩命令",
            _ => "命令"
        };

        _writer.WriteLine($"序号,时间,速度,用户位置,转矩,电流,{cmdHeader},母线电压,第二编码器,线圈温度,模块温度,错误码,已运行时间");
        _recordIndex = 0;
        _elapsedTimeS = 0;
        _mode = mode;
    }

    public void Record(int loop, string phase, MotorRealtimeData data, double elapsedTimeS, int? velocityCmd = null, int? positionCmd = null, short? torqueCmd = null)
    {
        if (_writer is null) return;

        _recordIndex++;
        _elapsedTimeS = elapsedTimeS;

        string cmdValue = _mode switch
        {
            TestMode.Velocity => velocityCmd?.ToString() ?? "",
            TestMode.Position => positionCmd?.ToString() ?? "",
            TestMode.Torque => torqueCmd?.ToString() ?? "",
            _ => ""
        };

        _writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{_recordIndex},{data.Timestamp:yyyy-MM-dd HH:mm:ss.fff}," +
            $"{data.ActualVelocity},{data.UserPosition},{data.ActualTorque},{data.ActualCurrent * 0.1:F1}," +
            $"{cmdValue}," +
            $"{data.BusVoltage},{data.Encoder2Position}," +
            $"{data.CoilTemperature},{data.ModuleTemperature}," +
            $"{data.AlarmCode},{elapsedTimeS:F1}"));

        // 每10条 flush 一次，确保数据及时落盘
        if (_recordIndex % 10 == 0)
            _writer.Flush();
    }

    public void Flush() => _writer?.Flush();

    public void Close()
    {
        _writer?.Flush();
        _writer?.Dispose();
        _writer = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
    }
}
