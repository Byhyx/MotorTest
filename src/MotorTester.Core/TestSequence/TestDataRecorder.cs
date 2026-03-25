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
    private int _modbusColumnCount;
    private bool _includeSensorColumns;

    public bool IsOpen => _writer is not null;

    /// <param name="modbusRegisters">轮询的 Modbus 寄存器地址列表，用于生成列头</param>
    public void Open(string filePath, TestMode mode = TestMode.Velocity, IReadOnlyList<ushort>? modbusRegisters = null,
        bool includeSensorColumns = false)
    {
        Close();
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _writer = new StreamWriter(filePath, append: false, Encoding.UTF8) { AutoFlush = false };

        string cmdHeader = mode switch
        {
            TestMode.Velocity => "速度命令",
            TestMode.Position => "位置命令",
            TestMode.Torque   => "转矩命令",
            _                 => "命令"
        };

        _modbusColumnCount = modbusRegisters?.Count ?? 0;
        _includeSensorColumns = includeSensorColumns;
        string modbusHeader = _modbusColumnCount > 0
            ? "," + string.Join(",", modbusRegisters!.Select(r => $"MB_0x{r:X4}"))
            : "";
        string sensorHeader = _includeSensorColumns ? ",SensorTorque,SensorSpeed,SensorPower" : "";

        _writer.WriteLine($"序号,时间,速度,用户位置,转矩,电流,{cmdHeader},母线电压,第二编码器,线圈温度,模块温度,错误码,已运行时间,负载步骤,负载描述{modbusHeader}{sensorHeader}");
        _recordIndex = 0;
        _elapsedTimeS = 0;
        _mode = mode;
    }

    public void Record(int loop, string phase, MotorRealtimeData data, double elapsedTimeS,
        int? velocityCmd = null, int? positionCmd = null, int? torqueCmd = null,
        int loadStep = 0, string loadDesc = "", ushort[]? modbusValues = null, TorqueSensorReading? sensorTelemetry = null)
    {
        if (_writer is null) return;

        _recordIndex++;
        _elapsedTimeS = elapsedTimeS;

        string cmdValue = _mode switch
        {
            TestMode.Velocity => velocityCmd?.ToString() ?? "",
            TestMode.Position => positionCmd?.ToString() ?? "",
            TestMode.Torque   => torqueCmd?.ToString() ?? "",
            _                 => ""
        };

        string modbusColumns = "";
        if (_modbusColumnCount > 0 && modbusValues is not null)
            modbusColumns = "," + string.Join(",", modbusValues.Take(_modbusColumnCount));
        else if (_modbusColumnCount > 0)
            modbusColumns = new string(',', _modbusColumnCount);

        string sensorColumns = "";
        if (_includeSensorColumns)
        {
            sensorColumns = sensorTelemetry is null
                ? ",,,"
                : string.Create(CultureInfo.InvariantCulture,
                    $",{sensorTelemetry.Value.Torque:F3},{sensorTelemetry.Value.Speed:F3},{sensorTelemetry.Value.Power:F3}");
        }

        _writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{_recordIndex},{data.Timestamp:yyyy-MM-dd HH:mm:ss.fff}," +
            $"{data.ActualVelocity},{data.UserPosition},{data.ActualTorque},{data.ActualCurrent * 0.1:F1}," +
            $"{cmdValue}," +
            $"{data.BusVoltage},{data.Encoder2Position}," +
            $"{data.CoilTemperature},{data.ModuleTemperature}," +
            $"{data.AlarmCode},{elapsedTimeS:F1},{loadStep},{loadDesc}{modbusColumns}{sensorColumns}"));

        if (_recordIndex % 5 == 0)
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
