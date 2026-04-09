using System.Globalization;
using System.Text;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 解析负载序列 CSV 文件（新格式，单位小时）。
/// 必须包含表头列：
/// Step,DurationH
/// 可选列：
/// SlaveId,Register,Value,TargetTorqueNm,Description
/// 要求：
/// - Value 与 TargetTorqueNm 至少填一个
/// - SlaveId/Register 为空或 0 时，运行时使用测试配置默认值
/// </summary>
public static class LoadSequenceParser
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static LoadSequenceParser()
        => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static List<LoadSequenceStep> ParseCsv(string filePath)
    {
        var lines = ReadAllLinesWithEncodingFallback(filePath);
        var dataLines = lines
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#'))
            .ToList();

        if (dataLines.Count < 2)
            throw new InvalidDataException("负载序列文件至少需要表头和 1 行数据。");

        var header = ParseCsvLine(dataLines[0]).Select(p => p.Trim()).ToArray();
        if (!IsHeader(header))
            throw new FormatException("首行必须是表头，且包含 Step 列。");

        var map = BuildHeaderIndex(header);
        var steps = new List<LoadSequenceStep>();

        for (var i = 1; i < dataLines.Count; i++)
        {
            var line = dataLines[i];
            var parts = ParseCsvLine(line);
            try
            {
                steps.Add(ParseStepByHeader(parts, map));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new FormatException($"CSV 第 {i + 1} 行解析失败: {ex.Message}");
            }
        }

        if (steps.Count == 0)
            throw new InvalidDataException("负载序列文件中没有有效步骤。");

        return steps;
    }

    private static bool IsHeader(string[] parts)
        => parts.Length > 0 && parts[0].Trim().Equals("Step", StringComparison.OrdinalIgnoreCase);

    private static LoadSequenceStep ParseStepByHeader(string[] parts, Dictionary<string, int> map)
    {
        int stepIndex = ParseInt(GetRequiredField(parts, map, "Step"), "Step");
        double durationHours = ParsePositiveDouble(GetRequiredField(parts, map, "DurationH"), "DurationH");

        byte slaveId = map.TryGetValue("SlaveId", out var slaveIndex)
            ? ParseByteOrDefault(GetField(parts, slaveIndex), 0)
            : (byte)0;

        ushort register = map.TryGetValue("Register", out var registerIndex)
            ? ParseUshortOrDefault(GetField(parts, registerIndex), 0)
            : (ushort)0;

        ushort value = map.TryGetValue("Value", out var valueIndex)
            ? ParseUshortOrDefault(GetField(parts, valueIndex), 0)
            : (ushort)0;

        double? targetTorqueNm = null;
        if (map.TryGetValue("TargetTorqueNm", out var torqueIndex))
        {
            var text = GetField(parts, torqueIndex);
            if (!string.IsNullOrWhiteSpace(text))
                targetTorqueNm = ParseDouble(text, "TargetTorqueNm");
        }

        if (targetTorqueNm is null && !map.ContainsKey("Value"))
            throw new FormatException("Value 与 TargetTorqueNm 至少需要一列。");
        if (targetTorqueNm is null && value == 0)
            throw new FormatException("Value 与 TargetTorqueNm 至少需要填写一个有效值。");

        string description = map.TryGetValue("Description", out var descIndex)
            ? GetField(parts, descIndex).Trim()
            : string.Empty;

        return new LoadSequenceStep
        {
            StepIndex = stepIndex,
            SlaveId = slaveId,
            Register = register,
            Value = value,
            TargetTorqueNm = targetTorqueNm,
            DurationHours = durationHours,
            Description = description
        };
    }

    private static Dictionary<string, int> BuildHeaderIndex(string[] header)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Length; i++)
        {
            var name = header[i].Trim();
            if (!string.IsNullOrWhiteSpace(name) && !map.ContainsKey(name))
                map[name] = i;
        }

        if (!map.ContainsKey("Step"))
            throw new FormatException("CSV 缺少 Step 列。");
        if (!map.ContainsKey("DurationH"))
            throw new FormatException("CSV 缺少 DurationH 列（单位：小时）。");

        return map;
    }

    private static string GetRequiredField(string[] parts, Dictionary<string, int> map, string name)
    {
        if (!map.TryGetValue(name, out var index))
            throw new FormatException($"CSV 缺少 {name} 列。");

        return GetField(parts, index);
    }

    private static string GetField(string[] parts, int index)
        => index >= 0 && index < parts.Length
            ? parts[index].Trim().TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000')
            : string.Empty;

    private static int ParseInt(string text, string name)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"{name} 值无效: {text}");
        return value;
    }

    private static double ParseDouble(string text, string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"{name} 值无效: {text}");
        return value;
    }

    private static double ParsePositiveDouble(string text, string name)
    {
        var value = ParseDouble(text, name);
        if (value <= 0)
            throw new FormatException($"{name} 必须大于 0: {text}");
        return value;
    }

    private static ushort ParseUshortOrDefault(string text, ushort defaultValue)
        => string.IsNullOrWhiteSpace(text) ? defaultValue : ParseUshort(text);

    private static byte ParseByteOrDefault(string text, byte defaultValue)
        => string.IsNullOrWhiteSpace(text) ? defaultValue : ParseByte(text);

    private static bool TryParseByte(string s, out byte value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static byte ParseByte(string s)
    {
        if (TryParseByte(s, out var value))
            return value;
        throw new FormatException($"SlaveId 值无效: {s}");
    }

    private static ushort ParseUshort(string s)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        return ushort.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    /// <summary>解析 CSV 行，支持带引号字段。</summary>
    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }

    private static string[] ReadAllLinesWithEncodingFallback(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
            return [];

        if (TryDecode(bytes, Utf8Strict, out var utf8Text))
            return SplitLines(utf8Text);

        var gb18030 = Encoding.GetEncoding("GB18030");
        if (TryDecode(bytes, gb18030, out var gbText))
            return SplitLines(gbText);

        return File.ReadAllLines(filePath, Encoding.UTF8);
    }

    private static bool TryDecode(byte[] bytes, Encoding encoding, out string text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }
}
