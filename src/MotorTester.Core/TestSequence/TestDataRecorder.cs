using System.Globalization;
using System.Text;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

/// <summary>测试过程数据记录器 — 实时追加写入 CSV</summary>
public sealed class TestDataRecorder : IDisposable
{
    private StreamWriter? _writer;
    private bool _disposed;

    public bool IsOpen => _writer is not null;

    public void Open(string filePath)
    {
        Close();
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _writer = new StreamWriter(filePath, append: false, Encoding.UTF8) { AutoFlush = false };
        _writer.WriteLine("Timestamp,Loop,Phase,Speed_rpm,Position_cnt,Current_01A,Voltage_V,Torque");
    }

    public void Record(int loop, string phase, MotorRealtimeData data)
    {
        if (_writer is null) return;
        _writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{data.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{loop},{phase}," +
            $"{data.ActualVelocity},{data.AbsolutePosition}," +
            $"{data.ActualCurrent},{data.BusVoltage},{data.ActualTorque}"));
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
