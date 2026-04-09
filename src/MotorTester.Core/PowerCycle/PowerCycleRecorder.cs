using System.IO;
using System.Text;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.PowerCycle;

/// <summary>上下电测试 CSV 记录器</summary>
public class PowerCycleRecorder
{
    private readonly string       _path;
    private readonly List<string> _fields;
    private readonly List<string> _compareFields;
    private readonly StreamWriter _writer;
    private readonly Dictionary<string, double> _lastDisableValues = new();

    // 所有可用字段名（与 MotorRealtimeData 属性对应）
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
    ];

    public static readonly IReadOnlyDictionary<string, string> FieldDisplayNames =
        new Dictionary<string, string>
        {
            ["ActualVelocity"]    = "实际速度(rpm)",
            ["AbsolutePosition"]  = "绝对位置(cnt)",
            ["ActualTorque"]      = "实际转矩",
            ["ActualCurrent"]     = "实际电流(×0.1A)",
            ["BusVoltage"]        = "母线电压(V)",
            ["AlarmCode"]         = "报警码",
            ["CoilTemperature"]   = "线圈温度",
            ["ModuleTemperature"] = "模块温度",
            ["Encoder2Position"]  = "第二编码器",
            ["ActualMode"]        = "模式显示",
            ["UserPosition"]      = "用户位置(cnt)",
            ["InternalEncoder"]   = "内部编码器(cnt)",
        };

    public PowerCycleRecorder(string path, List<string> fields, List<string> compareFields)
    {
        _path   = path;
        _fields = fields;
        _compareFields = compareFields;

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        _writer = new StreamWriter(path, append: false, Encoding.UTF8);

        // 写表头
        var header = new List<string> { "循环次数", "记录时间", "记录标签", "备注" };
        foreach (var f in _fields)
        {
            header.Add(FieldDisplayNames.TryGetValue(f, out var n) ? n : f);
            if (_compareFields.Contains(f))
                header.Add($"{(FieldDisplayNames.TryGetValue(f, out var dn) ? dn : f)}_差值");
        }
        _writer.WriteLine(string.Join(",", header));
    }

    public void Record(int loopIndex, MotorRealtimeData data, string label = "", string remark = "")
    {
        var row = new List<string>
        {
            loopIndex.ToString(),
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            label,
            remark
        };

        foreach (var f in _fields)
        {
            double currentValue = f switch
            {
                "ActualVelocity"    => data.ActualVelocity,
                "AbsolutePosition"  => data.AbsolutePosition,
                "ActualTorque"      => data.ActualTorque,
                "ActualCurrent"     => data.ActualCurrent,
                "BusVoltage"        => data.BusVoltage,
                "AlarmCode"         => data.AlarmCode,
                "CoilTemperature"   => data.CoilTemperature,
                "ModuleTemperature" => data.ModuleTemperature,
                "Encoder2Position"  => data.Encoder2Position,
                "ActualMode"        => data.ActualMode,
                "UserPosition"      => data.UserPosition,
                "InternalEncoder"   => data.InternalEncoder,
                _                   => 0
            };

            row.Add(f switch
            {
                "AlarmCode" => $"0x{data.AlarmCode:X8}",
                "ActualMode" => $"0x{data.ActualMode:X2}",
                _ => currentValue.ToString()
            });

            // 计算差值（第N次使能后 - 第N-1次下使能后）
            if (_compareFields.Contains(f))
            {
                string diffText = "";
                if (label == "使能后" && _lastDisableValues.TryGetValue(f, out var lastDisable))
                {
                    double diff = currentValue - lastDisable;
                    diffText = diff.ToString("F2");
                }
                else if (label == "下使能后")
                {
                    _lastDisableValues[f] = currentValue;
                }

                row.Add(diffText);
            }
        }

        _writer.WriteLine(string.Join(",", row));
        _writer.Flush();
    }

    public void Flush() => _writer.Flush();

    public void Dispose() => _writer.Dispose();

    /// <summary>
    /// 读取 CSV，计算指定字段的上下电差值（使能后 - 上次下使能后），
    /// 返回每个字段的 (最大差值, 最小差值)
    /// </summary>
    public static Dictionary<string, (double Max, double Min)> AnalyzeDiff(
        string csvPath, IEnumerable<string> compareFields)
    {
        var result = new Dictionary<string, (double Max, double Min)>();
        if (!File.Exists(csvPath)) return result;

        var lines = File.ReadAllLines(csvPath, Encoding.UTF8);
        if (lines.Length < 2) return result;

        // 解析表头
        var headers = lines[0].Split(',');
        int labelIdx = Array.IndexOf(headers, "记录标签");
        if (labelIdx < 0) return result;

        // 找各字段列索引
        var fieldIndices = new Dictionary<string, int>();
        foreach (var f in compareFields)
        {
            var displayName = FieldDisplayNames.TryGetValue(f, out var n) ? n : f;
            int idx = Array.IndexOf(headers, displayName);
            if (idx >= 0) fieldIndices[f] = idx;
        }
        if (fieldIndices.Count == 0) return result;

        // 收集每行数据，按标签分组
        var enableRows  = new List<string[]>();  // 使能后
        var disableRows = new List<string[]>();  // 下使能后

        foreach (var line in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');
            if (cols.Length <= labelIdx) continue;
            var label = cols[labelIdx].Trim();
            if (label == "使能后")   enableRows.Add(cols);
            if (label == "下使能后") disableRows.Add(cols);
        }

        // 差值 = 第N次使能后 - 第(N-1)次下使能后（N从1开始，需要前一次下使能后）
        foreach (var (field, colIdx) in fieldIndices)
        {
            var diffs = new List<double>();
            int pairCount = Math.Min(enableRows.Count, disableRows.Count);
            // enableRows[i] 对应 disableRows[i-1]（i>=1）
            for (int i = 1; i < pairCount; i++)
            {
                if (!double.TryParse(enableRows[i][colIdx],  out double en))  continue;
                if (!double.TryParse(disableRows[i - 1][colIdx], out double dis)) continue;
                diffs.Add(en - dis);
            }
            if (diffs.Count > 0)
                result[field] = (diffs.Max(), diffs.Min());
        }

        return result;
    }
}
