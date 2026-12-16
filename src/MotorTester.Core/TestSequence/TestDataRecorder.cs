using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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

    /// <summary>单个 XLSX 分卷的默认最大数据行数（不含表头），满后自动开新分卷。</summary>
    private const int DefaultMaxRowsPerFile = 50000;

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
        "SensorTorque",
        "SensorSpeed",
        "SensorPower",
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
            ["SensorTorque"] = "传感器扭矩(Nm)",
            ["SensorSpeed"] = "传感器转速(rpm)",
            ["SensorPower"] = "传感器功率(W)",
        };

    private string? _filePath;
    private string? _basePath;
    private string? _journalPath;
    private bool _disposed;
    private readonly int _maxRowsPerFile;
    private List<string[]> _pendingRowsBuffer = [];
    private List<string> _headerColumns = [];
    private int _recordIndex;
    private double _elapsedTimeS;
    private double _elapsedTimeOffsetS;
    private int _currentVolumeRows;
    private int _journalRowCount;
    private int _volumeNumber = 1;
    private int _modbusColumnCount;
    private bool _includeLinkageTorqueColumns;
    private List<string> _recordFields = [];
    private double? _userSetTorque;
    private TorqueSensorReading? _latestSensorTelemetry;

    public TestDataRecorder() : this(DefaultMaxRowsPerFile) { }

    /// <summary>内部构造函数：允许测试用小分卷行数验证滚动逻辑。</summary>
    internal TestDataRecorder(int maxRowsPerFile)
    {
        _maxRowsPerFile = Math.Max(1, maxRowsPerFile);
    }

    public bool IsOpen => _filePath is not null;

    public void Open(
        string filePath,
        TestMode mode = TestMode.Velocity,
        IReadOnlyList<string>? recordFields = null,
        IReadOnlyList<ushort>? modbusRegisters = null,
        bool includeLinkageTorqueColumns = false)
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

        _headerColumns = BuildHeaderColumns(_recordFields, modbusRegisters,
            includeLinkageTorqueColumns);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        // 确保 xlsx 后缀
        if (!filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            filePath += ".xlsx";

        _basePath = GetBasePath(filePath);
        _volumeNumber = 1;
        _filePath = FindLastVolume(_basePath, out _volumeNumber);
        _journalPath = BuildJournalPath(_filePath);
        _pendingRowsBuffer = [];
        _recordIndex = 0;
        _elapsedTimeOffsetS = 0d;
        _currentVolumeRows = 0;
        _journalRowCount = 0;

        var loaded = false;
        if (File.Exists(_filePath))
        {
            // 上次异常退出时可能留下 journal，先合并，避免丢失已落盘记录。
            if (File.Exists(_journalPath))
                FinalizeWorkbookAndRollover();

            loaded = TryLoadExistingFile();
        }

        if (!loaded)
        {
            // 已有分卷但表头不匹配/加载失败：开新分卷，避免破坏已有数据。
            if (File.Exists(_filePath))
                RollToNextVolume();

            CreateInitialWorkbook(_filePath);
        }

        // 当前分卷已写满：直接滚动到新分卷，后续记录写入新卷。
        if (_currentVolumeRows >= _maxRowsPerFile)
            RollToNextVolume();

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

            _currentVolumeRows = lastRow - 1;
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
            _currentVolumeRows = 0;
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
            SanitizeText(recordMode),
        };

        _latestSensorTelemetry = sensorTelemetry;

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
            rowColumns.Add(FormatOptionalDouble(sequenceTorqueSetting));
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
        FinalizeWorkbookAndRollover();
        _filePath = null;
        _basePath = null;
        _journalPath = null;
        _pendingRowsBuffer.Clear();
        _headerColumns.Clear();
        _currentVolumeRows = 0;
        _journalRowCount = 0;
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
        bool includeLinkageTorqueColumns = false)
    {
        var header = new List<string>
        {
            "序号", "系统时间", "已运行时间", "循环", "阶段",
            "记录方式"
        };

        header.AddRange(recordFields.Select(f =>
            FieldDisplayNames.TryGetValue(f, out var displayName) ? displayName : f));

        var modbusCols = modbusRegisters?.Count ?? 0;
        if (modbusCols > 0 && modbusRegisters is not null)
            header.AddRange(modbusRegisters.Select(r => $"MB_0x{r:X4}"));

        if (includeLinkageTorqueColumns)
        {
            header.Add("测试序列设置扭矩值");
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

            _journalRowCount += _pendingRowsBuffer.Count;
            _pendingRowsBuffer.Clear();

            // journal 攒满一卷即合并进 XLSX 并滚动分卷，避免 Close 时一次性处理海量数据。
            if (_journalRowCount >= _maxRowsPerFile)
                FinalizeWorkbookAndRollover();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder save failed: {ex}");
        }
    }

    /// <summary>
    /// 把 journal 数据合并进当前分卷 XLSX；当前分卷写满后自动滚动到下一个分卷。
    /// 分卷文件命名：用户命名_1.xlsx、用户命名_2.xlsx、用户命名_3.xlsx……
    /// </summary>
    private void FinalizeWorkbookAndRollover()
    {
        if (_filePath is null || _journalPath is null || !File.Exists(_journalPath))
            return;

        var sourceJournalPath = _journalPath;
        try
        {
            var allRows = new List<string[]>();
            foreach (var line in File.ReadLines(sourceJournalPath, Encoding.UTF8))
                allRows.Add([.. ParseCsvLine(line)]);

            int idx = 0;
            while (idx < allRows.Count)
            {
                if (File.Exists(_filePath))
                {
                    // 已有分卷：以实际行数为准计算剩余空间，避免超出分卷上限。
                    using var wb = new XLWorkbook(_filePath);
                    var ws = wb.Worksheet(1);
                    int lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
                    _currentVolumeRows = Math.Max(0, lastRow - 1);

                    if (_currentVolumeRows >= _maxRowsPerFile)
                    {
                        RollToNextVolume();
                        continue; // 已满：滚动到新分卷，重新进入循环
                    }

                    int startRow = lastRow + 1;
                    int space = _maxRowsPerFile - _currentVolumeRows;
                    int take = Math.Min(space, allRows.Count - idx);
                    for (int r = 0; r < take; r++)
                    {
                        var rowData = allRows[idx + r];
                        for (int c = 0; c < rowData.Length; c++)
                            ws.Cell(startRow + r, c + 1).Value = rowData[c];
                    }

                    wb.SaveAs(_filePath);
                    _currentVolumeRows += take;
                    idx += take;
                }
                else
                {
                    // 新分卷：从空表头创建，一次写入当前分卷允许的行数。
                    using var wb = new XLWorkbook();
                    var ws = wb.Worksheets.Add("TestData");
                    WriteHeader(ws);
                    ApplyInitialColumnWidths(ws);

                    int take = Math.Min(_maxRowsPerFile, allRows.Count - idx);
                    for (int r = 0; r < take; r++)
                    {
                        var rowData = allRows[idx + r];
                        for (int c = 0; c < rowData.Length; c++)
                            ws.Cell(2 + r, c + 1).Value = rowData[c];
                    }

                    wb.SaveAs(_filePath);
                    _currentVolumeRows = take;
                    idx += take;
                }
            }

            File.Delete(sourceJournalPath);
            _journalRowCount = 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TestDataRecorder finalize failed: {ex}");
        }
    }

    /// <summary>滚动到下一个分卷，更新当前文件路径与 journal 路径。</summary>
    private void RollToNextVolume()
    {
        if (_basePath is null)
            return;

        _volumeNumber++;
        _filePath = BuildVolumePath(_basePath, _volumeNumber);
        _journalPath = BuildJournalPath(_filePath);
        _currentVolumeRows = 0;
        _journalRowCount = 0;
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

    /// <summary>
    /// 递归剥离 _数字 后缀，得到分卷系列的用户命名基准路径。
    /// 例：耐久测试_20260817_2.xlsx → 耐久测试_20260817.xlsx
    /// 仅当该文件确实是分卷（所属系列存在其他分卷，或基准名本身是用户命名）
    /// 时才剥离，避免把用户自行命名的 "xxx_1.xlsx" 误判为分卷。
    /// </summary>
    private static string GetBasePath(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        var name = Path.GetFileNameWithoutExtension(filePath);
        var ext = Path.GetExtension(filePath);

        if (Regex.IsMatch(name, @"_\d+$") && IsVolumeFile(filePath))
        {
            var baseName = Regex.Match(name, @"^(.*)_\d+$").Groups[1].Value;
            return GetBasePath(Path.Combine(dir ?? "", baseName + ext));
        }

        if (string.IsNullOrEmpty(dir))
            return name + ext;
        return Path.Combine(dir, name + ext);
    }

    /// <summary>判断文件是否是某分卷系列的分卷（而非用户命名基准文件）。</summary>
    private static bool IsVolumeFile(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        var name = Path.GetFileNameWithoutExtension(filePath);
        var ext = Path.GetExtension(filePath);
        var match = Regex.Match(name, @"^(.*)_(\d+)$");
        if (!match.Success)
            return false;

        var baseName = match.Groups[1].Value;
        var basePath = Path.Combine(dir ?? "", baseName + ext);
        var volumeNumber = int.Parse(match.Groups[2].Value);

        // 系列存在其他分卷：编号>1 时看卷1，卷1 时看卷2。
        var sibling = volumeNumber > 1
            ? BuildVolumePath(basePath, 1)
            : BuildVolumePath(basePath, 2);
        if (File.Exists(sibling))
            return true;

        // 基准名本身以 _数字 结尾且不是分卷，说明基准名是用户命名，本文件是它的分卷。
        if (Regex.IsMatch(baseName, @"_\d+$"))
            return !IsVolumeFile(basePath);

        return false;
    }

    /// <summary>根据基准路径与分卷号构建分卷路径（如 基准名_1.xlsx、基准名_2.xlsx）。</summary>
    private static string BuildVolumePath(string basePath, int volumeNumber)
    {
        var ext = Path.GetExtension(basePath);
        return Path.ChangeExtension(basePath, null) + $"_{volumeNumber}" + ext;
    }

    /// <summary>定位最后一个已存在的分卷，返回其路径与分卷号。</summary>
    private static string FindLastVolume(string basePath, out int volumeNumber)
    {
        int lastNumber = 0;
        int misses = 0;
        for (int n = 1; n <= 10000 && misses < 3; n++)
        {
            var path = BuildVolumePath(basePath, n);
            if (File.Exists(path))
            {
                lastNumber = n;
                misses = 0;
            }
            else
            {
                misses++;
            }
        }

        volumeNumber = lastNumber == 0 ? 1 : lastNumber;
        return BuildVolumePath(basePath, volumeNumber);
    }

    /// <summary>删除整个分卷系列（含 journal），供 UI 层"覆盖已有文件"时调用。</summary>
    public static void DeleteVolumeSeries(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        var basePath = GetBasePath(filePath);
        int misses = 0;
        for (int n = 1; n <= 10000 && misses < 3; n++)
        {
            var path = BuildVolumePath(basePath, n);
            if (!File.Exists(path))
            {
                misses++;
                continue;
            }

            misses = 0;
            try { File.Delete(path); } catch { }
            var journal = path + ".journal.csv";
            if (File.Exists(journal))
            {
                try { File.Delete(journal); } catch { }
            }
        }
    }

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
        "SensorTorque" => _latestSensorTelemetry?.Torque.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
        "SensorSpeed" => _latestSensorTelemetry?.Speed.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
        "SensorPower" => _latestSensorTelemetry?.Power.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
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
