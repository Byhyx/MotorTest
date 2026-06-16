using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

public static class TestRecordModes
{
    public const string Time = "Time";
    public const string PowerCycleBefore = "PowerCycleBefore";
    public const string PowerCycleAfter = "PowerCycleAfter";
}

/// <summary>
/// 测试过程数据记录器：缓冲区写入，Close 时输出 XLSX。
/// </summary>
public sealed class TestDataRecorder : IDisposable
{
    private const int AutoSaveBatchSize = 50;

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

    private string? _filePath;
    private string? _journalPath;
    private bool _disposed;
    private List<string[]> _pendingRowsBuffer = [];
    private List<string> _headerColumns = [];
    private int _recordIndex;
    private double _elapsedTimeS;
    private double _elapsedTimeOffsetS;
    private int _persistedRowCount;
    private int _modbusColumnCount;
    private bool _includeLinkageTorqueColumns;
    private bool _includeSensorColumns;
    private bool _includeSensorTorqueColumn;
    private List<string> _recordFields = [];
    private double? _userSetTorque;

    public bool IsOpen => _filePath is not null;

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

        _headerColumns = BuildHeaderColumns(_recordFields, modbusRegisters,
            includeLinkageTorqueColumns, includeSensorColumns);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        // 确保 xlsx 后缀
        if (!filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            filePath += ".xlsx";

        _filePath = filePath;
        _journalPath = BuildJournalPath(filePath);
        _pendingRowsBuffer = [];
        _recordIndex = 0;
        _elapsedTimeOffsetS = 0d;
        _persistedRowCount = 0;

        // 已有文件：尝试读取最后一行用于追加；格式不匹配则从头创建。
        if (!File.Exists(filePath) || !TryLoadExistingFile())
            CreateInitialWorkbook(filePath);

        // 上次异常退出时可能留下 journal，先合并，避免丢失已落盘记录。
        if (File.Exists(_journalPath))
        {
            FinalizeWorkbook();
            TryLoadExistingFile();
        }

        _elapsedTimeS = _elapsedTimeOffsetS;
    }

    // 尝试读取已有 xlsx 的最后一行，成功则设置追加位置、序号和已运行时间。
    private bool TryLoadExistingFile()
    {
        try
        {
            using var wb = new XLWorkbook(_filePath);
            var ws = wb.Worksheet(1);
            int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
            if (_headerColumns.Count > 0 && lastCol != _headerColumns.Count)
                return false; // 表头列数不匹配，不追加

            int lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            if (lastRow <= 1)
                return true; // 仅表头，无数据

            _persistedRowCount = lastRow - 1;
            var last = new string[lastCol];
            for (int c = 0; c < lastCol; c++)
                last[c] = ws.Cell(lastRow, c + 1).GetString();
            if (last.Length >= 3)
            {
                int.TryParse(last[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _recordIndex);
                double.TryParse(last[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _elapsedTimeOffsetS);
            }

            return true;
        }
        catch
        {
            // 文件损坏或格式不符，从头开始
            _pendingRowsBuffer = [];
            _recordIndex = 0;
            _elapsedTimeOffsetS = 0d;
            _persistedRowCount = 0;
            return false;
        }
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
        if (_filePath is null)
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
        _pendingRowsBuffer.Add([.. rowColumns]);

        if (_pendingRowsBuffer.Count >= AutoSaveBatchSize)
            FlushInternal();
    }

    public void Flush() => FlushInternal();

    public void Close()
    {
        FlushInternal();
        FinalizeWorkbook();
        _filePath = null;
        _journalPath = null;
        _pendingRowsBuffer.Clear();
        _headerColumns.Clear();
        _persistedRowCount = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
    }

    public void SetUserTorque(double? value) => _userSetTorque = value;

    /// <summary>构建列标题列表（供导出校验等外部使用）</summary>
    public static List<string> BuildHeaderColumns(
        IReadOnlyList<string> recordFields,
        IReadOnlyList<ushort>? modbusRegisters = null,
        bool includeLinkageTorqueColumns = false,
        bool includeSensorColumns = false)
    {
        var includeSensorTorqueColumn = includeSensorColumns && !includeLinkageTorqueColumns;

        var header = new List<string>
        {
            "序号", "系统时间", "已运行时间", "循环", "阶段",
            "负载步骤", "负载描述", "记录方式", "记录标签"
        };

        header.AddRange(recordFields.Select(f =>
            FieldDisplayNames.TryGetValue(f, out var displayName) ? displayName : f));

        var modbusCols = modbusRegisters?.Count ?? 0;
        if (modbusCols > 0 && modbusRegisters is not null)
            header.AddRange(modbusRegisters.Select(r => $"MB_0x{r:X4}"));

        if (includeLinkageTorqueColumns)
        {
            header.Add("测试序列设置扭矩值");
            header.Add("扭矩传感器扭矩值");
        }

        if (includeSensorColumns)
        {
            if (includeSensorTorqueColumn)
                header.Add("SensorTorque");
            header.Add("扭矩传感器速度值");
            header.Add("扭矩传感器功率值");
        }

        header.Add("备注");
        return header;
    }

    private void FlushInternal()
    {
        if (_filePath is null || _pendingRowsBuffer.Count == 0)
            return;

        try
        {
            if (_journalPath is null)
                _journalPath = BuildJournalPath(_filePath);

            using var writer = new StreamWriter(_journalPath, append: true, Encoding.UTF8);
            foreach (var row in _pendingRowsBuffer)
                writer.WriteLine(ToCsvLine(row));

            _pendingRowsBuffer.Clear();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder save failed: {ex}");
        }
    }

    private void FinalizeWorkbook()
    {
        if (_filePath is null || _journalPath is null || !File.Exists(_journalPath))
            return;

        try
        {
            using var wb = File.Exists(_filePath)
                ? new XLWorkbook(_filePath)
                : new XLWorkbook();

            var ws = wb.Worksheets.FirstOrDefault()
                     ?? wb.Worksheets.Add("TestData");

            if (ws.LastRowUsed() is null)
            {
                WriteHeader(ws);
                ApplyInitialColumnWidths(ws);
            }

            int startRow = (ws.LastRowUsed()?.RowNumber() ?? 1) + 1;
            int rowOffset = 0;
            foreach (var line in File.ReadLines(_journalPath, Encoding.UTF8))
            {
                var rowData = ParseCsvLine(line);
                for (int c = 0; c < rowData.Count; c++)
                    ws.Cell(startRow + rowOffset, c + 1).Value = rowData[c];
                rowOffset++;
            }

            wb.SaveAs(_filePath);
            _persistedRowCount += rowOffset;
            File.Delete(_journalPath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder finalize failed: {ex}");
        }
    }

    private void CreateInitialWorkbook(string filePath)
    {
        try
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("TestData");
            WriteHeader(ws);
            ApplyInitialColumnWidths(ws);
            wb.SaveAs(filePath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder init failed: {ex}");
        }
    }

    private void WriteHeader(IXLWorksheet ws)
    {
        for (int c = 0; c < _headerColumns.Count; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = _headerColumns[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromArgb(217, 225, 242);
        }

        ws.SheetView.FreezeRows(1);
    }

    private void ApplyInitialColumnWidths(IXLWorksheet ws)
    {
        for (int c = 1; c <= _headerColumns.Count; c++)
            ws.Column(c).Width = Math.Clamp(_headerColumns[c - 1].Length + 2, 8, 40);
    }

    private static string BuildJournalPath(string filePath)
        => filePath + ".journal.csv";

    private static string ToCsvLine(IEnumerable<string> columns)
        => string.Join(",", columns.Select(EscapeCsv));

    private static string EscapeCsv(string? value)
    {
        value ??= string.Empty;
        bool needsQuotes = value.Contains(',')
                           || value.Contains('"')
                           || value.Contains('\r')
                           || value.Contains('\n');

        if (!needsQuotes)
            return value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            else if (ch == ',')
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else
            {
                current.Append(ch);
            }
        }

        result.Add(current.ToString());
        return result;
    }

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

    private static string SanitizeText(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000');
    }
}
