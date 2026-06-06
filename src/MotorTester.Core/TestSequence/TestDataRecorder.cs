using System.Globalization;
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
    private bool _disposed;
    private List<string[]> _rows = [];
    private List<string> _headerColumns = [];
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
        _rows = [];
        _recordIndex = 0;
        _elapsedTimeOffsetS = 0d;

        // 已有文件：尝试加载已有数据用于追加
        if (File.Exists(filePath))
            TryLoadExistingFile();

        _elapsedTimeS = _elapsedTimeOffsetS;
        _pendingRows = 0;
    }

    // 尝试加载已有 xlsx 的数据行，成功则设置 _recordIndex 和 _elapsedTimeOffsetS
    private void TryLoadExistingFile()
    {
        try
        {
            using var wb = new XLWorkbook(_filePath);
            var ws = wb.Worksheet(1);
            int lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
            if (lastRow <= 1) return; // 仅表头，无数据

            int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
            if (_headerColumns.Count > 0 && lastCol != _headerColumns.Count)
                return; // 表头列数不匹配，不追加

            for (int r = 2; r <= lastRow; r++)
            {
                var rowData = new string[lastCol];
                for (int c = 0; c < lastCol; c++)
                    rowData[c] = ws.Cell(r, c + 1).GetString();
                _rows.Add(rowData);
            }

            // 从最后一行解析序号和已运行时间
            if (_rows.Count > 0)
            {
                var last = _rows[^1];
                if (last.Length >= 3)
                {
                    int.TryParse(last[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _recordIndex);
                    double.TryParse(last[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _elapsedTimeOffsetS);
                }
            }
        }
        catch
        {
            // 文件损坏或格式不符，从头开始
            _rows = [];
            _recordIndex = 0;
            _elapsedTimeOffsetS = 0d;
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
        _rows.Add([.. rowColumns]);
        _pendingRows++;

        if (_pendingRows >= AutoSaveBatchSize)
            FlushInternal();
    }

    public void Flush() => FlushInternal();

    public void Close()
    {
        FlushInternal();
        _filePath = null;
        _rows.Clear();
        _headerColumns.Clear();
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
        if (_filePath is null || _rows.Count == 0)
            return;

        try
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("TestData");

            // 写表头
            for (int c = 0; c < _headerColumns.Count; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = _headerColumns[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromArgb(217, 225, 242);
            }

            // 写数据行
            for (int r = 0; r < _rows.Count; r++)
            {
                var rowData = _rows[r];
                for (int c = 0; c < rowData.Length; c++)
                    ws.Cell(r + 2, c + 1).Value = rowData[c];
            }

            ws.Columns().AdjustToContents(1, _headerColumns.Count, 8, 40);
            ws.SheetView.FreezeRows(1);
            wb.SaveAs(_filePath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder save failed: {ex}");
        }

        _pendingRows = 0;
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
