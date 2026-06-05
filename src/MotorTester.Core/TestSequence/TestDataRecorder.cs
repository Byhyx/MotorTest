using System.Globalization;
using System.Text;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

public static class TestRecordModes
{
    public const string Time = "Time";
    public const string PowerCycleBefore = "PowerCycleBefore";
    public const string PowerCycleAfter = "PowerCycleAfter";
}

/// <summary>
/// 测试过程数据记录器：实时追加写入 CSV。
/// </summary>
public sealed class TestDataRecorder : IDisposable
{
    private const int FlushBatchSize = 10;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    public static readonly IReadOnlyList<string> AllFields =
    [
        "ActualVelocity",
        "AbsolutePosition",
        "ActualTorque",
        "ActualCurrent",
        "BusVoltage",
        "AlarmCode",
        "CoilTemperature",
        "ModuleTemperature",
        "Encoder2Position",
        "ActualMode",
        "UserPosition",
        "InternalEncoder",
        "SetTorque",
    ];

    public static readonly IReadOnlyDictionary<string, string> FieldDisplayNames =
        new Dictionary<string, string>
        {
            ["ActualVelocity"] = "实际速度(rpm)",
            ["AbsolutePosition"] = "绝对位置(cnt)",
            ["ActualTorque"] = "实际转矩",
            ["ActualCurrent"] = "实际电流(×0.1A)",
            ["BusVoltage"] = "母线电压(V)",
            ["AlarmCode"] = "报警码",
            ["CoilTemperature"] = "线圈温度",
            ["ModuleTemperature"] = "模块温度",
            ["Encoder2Position"] = "第二编码器",
            ["ActualMode"] = "模式显示",
            ["UserPosition"] = "用户位置(cnt)",
            ["InternalEncoder"] = "内部编码器(cnt)",
            ["SetTorque"] = "设定扭矩(Nm)",
        };

    private StreamWriter? _writer;
    private bool _disposed;
    private int _recordIndex;
    private double _elapsedTimeS;
    private double _elapsedTimeOffsetS;
    private int _modbusColumnCount;
    private bool _includeLinkageTorqueColumns;
    private bool _includeSensorColumns;
    private bool _includeSensorTorqueColumn;
    private List<string> _recordFields = [];
    private double? _userSetTorque;
    private int _pendingRows;
    private DateTime _lastFlushUtc;

    public bool IsOpen => _writer is not null;

    /// <summary>构建 CSV 表头（用于校验已有文件）</summary>
    public static string BuildExpectedHeader(
        IReadOnlyList<string>? recordFields = null,
        IReadOnlyList<ushort>? modbusRegisters = null,
        bool includeLinkageTorqueColumns = false,
        bool includeSensorColumns = false)
    {
        var fields = recordFields?
            .Where(AllFields.Contains)
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];
        if (fields.Count == 0)
            fields = [.. AllFields];

        var modbusCols = modbusRegisters?.Count ?? 0;
        var includeSensorTorqueColumn = includeSensorColumns && !includeLinkageTorqueColumns;

        var headerColumns = new List<string>
        {
            "序号",
            "系统时间",
            "已运行时间",
            "循环",
            "阶段",
            "负载步骤",
            "负载描述",
            "记录方式",
            "记录标签"
        };

        headerColumns.AddRange(fields.Select(f =>
            FieldDisplayNames.TryGetValue(f, out var displayName) ? displayName : f));

        if (modbusCols > 0 && modbusRegisters is not null)
            headerColumns.AddRange(modbusRegisters.Select(r => $"MB_0x{r:X4}"));

        if (includeLinkageTorqueColumns)
        {
            headerColumns.Add("测试序列设置扭矩值");
            headerColumns.Add("扭矩传感器扭矩值");
        }

        if (includeSensorColumns)
        {
            if (includeSensorTorqueColumn)
                headerColumns.Add("SensorTorque");
            headerColumns.Add("扭矩传感器速度值");
            headerColumns.Add("扭矩传感器功率值");
        }

        headerColumns.Add("备注");
        return string.Join(",", headerColumns);
    }

    /// <summary>校验已有 CSV 文件的表头是否与预期一致</summary>
    public static bool ValidateHeader(string filePath, string expectedHeader)
    {
        if (!File.Exists(filePath))
            return false;

        try
        {
            var firstLine = File.ReadLines(filePath, Encoding.UTF8).FirstOrDefault();
            return firstLine is not null && firstLine.Trim() == expectedHeader;
        }
        catch
        {
            return false;
        }
    }

    /// <param name="modbusRegisters">轮询的 Modbus 寄存器地址列表，用于生成列头</param>
    public void Open(
        string filePath,
        TestMode mode = TestMode.Velocity,
        IReadOnlyList<string>? recordFields = null,
        IReadOnlyList<ushort>? modbusRegisters = null,
        bool includeLinkageTorqueColumns = false,
        bool includeSensorColumns = false)
    {
        Close();

        _recordFields = recordFields?
            .Where(AllFields.Contains)
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];
        if (_recordFields.Count == 0)
            _recordFields = [.. AllFields];

        _modbusColumnCount = modbusRegisters?.Count ?? 0;
        _includeLinkageTorqueColumns = includeLinkageTorqueColumns;
        _includeSensorColumns = includeSensorColumns;
        _includeSensorTorqueColumn = _includeSensorColumns && !_includeLinkageTorqueColumns;

        var expectedHeader = BuildExpectedHeader(recordFields, modbusRegisters,
            includeLinkageTorqueColumns, includeSensorColumns);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        bool append = File.Exists(filePath) && ValidateHeader(filePath, expectedHeader);
        var appendState = append ? ReadLastRecordState(filePath) : (RecordIndex: 0, ElapsedTimeS: 0d);

        var fileStream = new FileStream(filePath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(fileStream, Encoding.UTF8) { AutoFlush = false };

        if (!append)
        {
            _writer.WriteLine(expectedHeader);
            _writer.Flush();
        }

        _recordIndex = appendState.RecordIndex;
        _elapsedTimeOffsetS = appendState.ElapsedTimeS;
        _elapsedTimeS = _elapsedTimeOffsetS;
        _pendingRows = 0;
        _lastFlushUtc = DateTime.UtcNow;
    }

    public void Record(
        int loop,
        string phase,
        MotorRealtimeData data,
        double elapsedTimeS,
        int loadStep = 0,
        string loadDesc = "",
        ushort[]? modbusValues = null,
        TorqueSensorReading? sensorTelemetry = null,
        double? sequenceTorqueSetting = null,
        double? sensorTorqueValue = null,
        string remark = "",
        string recordMode = TestRecordModes.Time,
        string recordTag = "",
        IReadOnlySet<string>? enabledFields = null)
    {
        if (_writer is null)
            return;

        _recordIndex++;
        _elapsedTimeS = _elapsedTimeOffsetS + elapsedTimeS;

        var rowColumns = new List<string>
        {
            _recordIndex.ToString(CultureInfo.InvariantCulture),
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            _elapsedTimeS.ToString("F1", CultureInfo.InvariantCulture),
            loop.ToString(CultureInfo.InvariantCulture),
            phase,
            loadStep.ToString(CultureInfo.InvariantCulture),
            SanitizeText(loadDesc),
            SanitizeText(recordMode),
            SanitizeText(recordTag),
        };

        rowColumns.AddRange(_recordFields.Select(f =>
            enabledFields is null || enabledFields.Contains(f)
                ? FormatFieldValue(f, data)
                : string.Empty));

        if (_modbusColumnCount > 0)
        {
            if (modbusValues is not null)
            {
                rowColumns.AddRange(modbusValues.Take(_modbusColumnCount)
                    .Select(v => v.ToString(CultureInfo.InvariantCulture)));

                if (modbusValues.Length < _modbusColumnCount)
                    rowColumns.AddRange(Enumerable.Repeat(string.Empty, _modbusColumnCount - modbusValues.Length));
            }
            else
            {
                rowColumns.AddRange(Enumerable.Repeat(string.Empty, _modbusColumnCount));
            }
        }

        if (_includeLinkageTorqueColumns)
        {
            var sensorTorque = sensorTorqueValue ?? sensorTelemetry?.Torque;
            rowColumns.Add(FormatOptionalDouble(sequenceTorqueSetting));
            rowColumns.Add(FormatOptionalDouble(sensorTorque));
        }

        if (_includeSensorColumns)
        {
            if (sensorTelemetry is null)
            {
                if (_includeSensorTorqueColumn)
                    rowColumns.Add(string.Empty);
                rowColumns.Add(string.Empty);
                rowColumns.Add(string.Empty);
            }
            else
            {
                if (_includeSensorTorqueColumn)
                    rowColumns.Add(sensorTelemetry.Value.Torque.ToString("F3", CultureInfo.InvariantCulture));
                rowColumns.Add(sensorTelemetry.Value.Speed.ToString("F3", CultureInfo.InvariantCulture));
                rowColumns.Add(sensorTelemetry.Value.Power.ToString("F3", CultureInfo.InvariantCulture));
            }
        }

        rowColumns.Add(SanitizeText(remark));
        WriteCsvRow(rowColumns);
        _pendingRows++;
        TryFlushBufferedRows();
    }

    public void Flush() => FlushInternal(DateTime.UtcNow);

    public void Close()
    {
        Flush();
        _writer?.Dispose();
        _writer = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Close();
        _disposed = true;
    }

    public void SetUserTorque(double? value) => _userSetTorque = value;

    private string FormatFieldValue(string field, MotorRealtimeData data) => field switch
    {
        "ActualVelocity" => data.ActualVelocity.ToString(CultureInfo.InvariantCulture),
        "AbsolutePosition" => data.AbsolutePosition.ToString(CultureInfo.InvariantCulture),
        "ActualTorque" => data.ActualTorque.ToString(CultureInfo.InvariantCulture),
        "ActualCurrent" => data.ActualCurrent.ToString(CultureInfo.InvariantCulture),
        "BusVoltage" => data.BusVoltage.ToString(CultureInfo.InvariantCulture),
        "AlarmCode" => $"0x{data.AlarmCode:X8}",
        "CoilTemperature" => data.CoilTemperature.ToString(CultureInfo.InvariantCulture),
        "ModuleTemperature" => data.ModuleTemperature.ToString(CultureInfo.InvariantCulture),
        "Encoder2Position" => data.Encoder2Position.ToString(CultureInfo.InvariantCulture),
        "ActualMode" => $"0x{data.ActualMode:X2}",
        "UserPosition" => data.UserPosition.ToString(CultureInfo.InvariantCulture),
        "InternalEncoder" => data.InternalEncoder.ToString(CultureInfo.InvariantCulture),
        "SetTorque" => _userSetTorque?.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
        _ => string.Empty
    };

    private static string FormatOptionalDouble(double? value)
        => value.HasValue ? value.Value.ToString("F3", CultureInfo.InvariantCulture) : string.Empty;

    private static (int RecordIndex, double ElapsedTimeS) ReadLastRecordState(string filePath)
    {
        try
        {
            string? lastLine = null;
            foreach (var line in File.ReadLines(filePath, Encoding.UTF8))
            {
                if (!string.IsNullOrWhiteSpace(line))
                    lastLine = line;
            }

            if (string.IsNullOrWhiteSpace(lastLine))
                return (0, 0d);

            var columns = lastLine.Split(',');
            if (columns.Length < 3)
                return (0, 0d);

            _ = int.TryParse(columns[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
            _ = double.TryParse(columns[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var elapsed);
            return (Math.Max(0, index), Math.Max(0d, elapsed));
        }
        catch
        {
            return (0, 0d);
        }
    }

    private void WriteCsvRow(IEnumerable<string> columns)
    {
        if (_writer is null)
            return;

        _writer.WriteLine(string.Join(",", columns.Select(EscapeCsv)));
    }

    private static string EscapeCsv(string? value)
    {
        var normalized = SanitizeText(value);
        if (normalized.Length == 0)
            return string.Empty;

        bool needsQuotes = normalized.Contains(',')
                           || normalized.Contains('"')
                           || normalized.Contains('\r')
                           || normalized.Contains('\n');

        if (!needsQuotes)
            return normalized;

        return "\"" + normalized.Replace("\"", "\"\"") + "\"";
    }

    private static string SanitizeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value.TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000');
    }

    private void TryFlushBufferedRows()
    {
        if (_writer is null || _pendingRows <= 0)
            return;

        var now = DateTime.UtcNow;
        if (_pendingRows >= FlushBatchSize || now - _lastFlushUtc >= FlushInterval)
            FlushInternal(now);
    }

    private void FlushInternal(DateTime nowUtc)
    {
        if (_writer is null)
            return;

        _writer.Flush();
        _pendingRows = 0;
        _lastFlushUtc = nowUtc;
    }
}
