using System.Globalization;
using System.Text;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 解析负载序列 CSV 文件（单位小时）。
/// 必须包含表头列：
/// Step,DurationH
/// 推荐列：
/// Mode（Velocity/Position/Torque）
/// 可选列：
/// SlaveId,Register,Value,TargetTorqueNm,Description
/// 以及各模式参数列（空值表示沿用全局设置）。
/// </summary>
public static class LoadSequenceParser
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly string[] ExportHeader =
    [
        "Step",
        "Mode",
        "SlaveId",
        "Register",
        "DurationH",
        "Value",
        "TargetTorqueNm",
        "VelocityRpm",
        "VelocityMotionMode",
        "VelocityForwardSeconds",
        "VelocityReverseSeconds",
        "VelocityStopMs",
        "VelocityAccelMs",
        "VelocityDecelMs",
        "PositionA",
        "PositionB",
        "PositionWindow",
        "ProfileVelocity",
        "AccelMs",
        "DecelMs",
        "MotorTargetTorque",
        "MotorTorqueMaxSpeed",
        "MotorTorqueRampMs",
        "Description",
    ];

    static LoadSequenceParser()
        => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static List<LoadSequenceStep> ParseCsv(string filePath)
    {
        var lines = ReadAllLinesWithEncodingFallback(filePath);
        var dataLines = lines
            .Select((line, index) => new { LineNumber = index + 1, Text = line.Trim() })
            .Where(x => !string.IsNullOrWhiteSpace(x.Text) && !x.Text.StartsWith('#'))
            .ToList();

        if (dataLines.Count < 2)
            throw new InvalidDataException("负载序列文件至少需要表头和 1 行数据。");

        var header = ParseCsvLine(dataLines[0].Text).Select(p => p.Trim()).ToArray();
        if (!IsHeader(header))
            throw new FormatException($"CSV 第 {dataLines[0].LineNumber} 行：首行必须是表头，且包含 Step 列。");

        var map = BuildHeaderIndex(header);
        var steps = new List<LoadSequenceStep>();

        for (var i = 1; i < dataLines.Count; i++)
        {
            var lineNumber = dataLines[i].LineNumber;
            var line = dataLines[i].Text;
            var parts = ParseCsvLine(line);
            try
            {
                steps.Add(ParseStepByHeader(parts, map));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                throw new FormatException($"CSV 第 {lineNumber} 行解析失败：{ex.Message}");
            }
        }

        if (steps.Count == 0)
            throw new InvalidDataException("负载序列文件中没有有效步骤。");

        return steps;
    }

    public static void SaveCsv(string filePath, IEnumerable<LoadSequenceStep> steps)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("导出路径不能为空。", nameof(filePath));
        if (steps is null)
            throw new ArgumentNullException(nameof(steps));

        var list = steps.ToList();
        if (list.Count == 0)
            throw new InvalidOperationException("负载序列为空，无法导出。");

        var lines = new List<string>(list.Count + 1)
        {
            string.Join(",", ExportHeader)
        };

        foreach (var step in list)
        {
            lines.Add(string.Join(",",
            [
                FormatInt(step.StepIndex),
                FormatEnum(step.Mode),
                FormatByte(step.SlaveId),
                FormatRegister(step.Register),
                FormatDurationHours(step.DurationHours),
                FormatUshort(step.Value),
                FormatNullableDouble(step.TargetTorqueNm),
                FormatNullableInt(step.VelocityRpm),
                FormatEnum(step.VelocityMotionMode),
                FormatNullableDouble(step.VelocityForwardSeconds),
                FormatNullableDouble(step.VelocityReverseSeconds),
                FormatNullableInt(step.VelocityStopMs),
                FormatNullableInt(step.VelocityAccelMs),
                FormatNullableInt(step.VelocityDecelMs),
                FormatNullableInt(step.PositionA),
                FormatNullableInt(step.PositionB),
                FormatNullableInt(step.PositionWindow),
                FormatNullableInt(step.ProfileVelocity),
                FormatNullableInt(step.AccelMs),
                FormatNullableInt(step.DecelMs),
                FormatNullableInt(step.MotorTargetTorque),
                FormatNullableInt(step.MotorTorqueMaxSpeed),
                FormatNullableInt(step.MotorTorqueRampMs),
                EscapeCsv(step.Description),
            ]));
        }

        File.WriteAllLines(filePath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static bool IsHeader(string[] parts)
        => parts.Length > 0 && parts[0].Trim().Equals("Step", StringComparison.OrdinalIgnoreCase);

    private static LoadSequenceStep ParseStepByHeader(string[] parts, Dictionary<string, int> map)
    {
        int stepIndex = ParsePositiveInt(GetRequiredField(parts, map, "Step"), "Step");
        double durationHours = ParsePositiveDouble(GetRequiredField(parts, map, "DurationH"), "DurationH");

        byte slaveId = ParseByteOrDefault(GetFieldByNames(parts, map, "SlaveId"), 0, "SlaveId");
        ushort register = ParseUshortOrDefault(GetFieldByNames(parts, map, "Register"), 0, "Register");

        var valueText = GetFieldByNames(parts, map, "Value");
        var targetTorqueText = GetFieldByNames(parts, map, "TargetTorqueNm");
        var hasValue = !string.IsNullOrWhiteSpace(valueText);
        var hasTargetTorque = !string.IsNullOrWhiteSpace(targetTorqueText);
        if (!hasValue && !hasTargetTorque)
            throw new FormatException("第 Value / TargetTorqueNm 列：至少需要填写一个。");

        ushort value = ParseUshortOrDefault(valueText, 0, "Value");
        double? targetTorqueNm = hasTargetTorque ? ParseDouble(targetTorqueText, "TargetTorqueNm") : null;

        string description = GetFieldByNames(parts, map, "Description");
        var mode = ParseTestModeOrNull(GetFieldByNames(parts, map, "Mode"));

        return new LoadSequenceStep
        {
            StepIndex = stepIndex,
            Mode = mode,
            SlaveId = slaveId,
            Register = register,
            Value = value,
            TargetTorqueNm = targetTorqueNm,
            DurationHours = durationHours,
            Description = description.Trim(),

            VelocityRpm = ParseNullableInt(GetFieldByNames(parts, map, "VelocityRpm"), "VelocityRpm"),
            VelocityMotionMode = ParseVelocityMotionModeOrNull(GetFieldByNames(parts, map, "VelocityMotionMode", "MotionMode")),
            VelocityForwardSeconds = ParseVelocityDurationSeconds(parts, map, "VelocityForwardSeconds", "ForwardSeconds", "VelocityForwardMs", "ForwardMs"),
            VelocityReverseSeconds = ParseVelocityDurationSeconds(parts, map, "VelocityReverseSeconds", "ReverseSeconds", "VelocityReverseMs", "ReverseMs"),
            VelocityStopMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "VelocityStopMs", "VelStopMs"), "VelocityStopMs"),
            VelocityAccelMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "VelocityAccelMs"), "VelocityAccelMs"),
            VelocityDecelMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "VelocityDecelMs"), "VelocityDecelMs"),

            PositionA = ParseNullableInt(GetFieldByNames(parts, map, "PositionA"), "PositionA"),
            PositionB = ParseNullableInt(GetFieldByNames(parts, map, "PositionB"), "PositionB"),
            PositionWindow = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "PositionWindow"), "PositionWindow"),
            ProfileVelocity = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "ProfileVelocity"), "ProfileVelocity"),
            AccelMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "AccelMs"), "AccelMs"),
            DecelMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "DecelMs"), "DecelMs"),

            MotorTargetTorque = ParseNullableInt(GetFieldByNames(parts, map, "MotorTargetTorque", "TargetTorque"), "MotorTargetTorque"),
            MotorTorqueMaxSpeed = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "MotorTorqueMaxSpeed", "TorqueMaxSpeed"), "MotorTorqueMaxSpeed"),
            MotorTorqueRampMs = ParseNullableNonNegativeInt(GetFieldByNames(parts, map, "MotorTorqueRampMs", "TorqueRampMs"), "MotorTorqueRampMs"),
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

    private static string GetFieldByNames(string[] parts, Dictionary<string, int> map, params string[] names)
    {
        foreach (var name in names)
        {
            if (map.TryGetValue(name, out var index))
                return GetField(parts, index);
        }
        return string.Empty;
    }

    private static bool TryGetFieldByName(string[] parts, Dictionary<string, int> map, string name, out string text)
    {
        if (map.TryGetValue(name, out var index))
        {
            text = GetField(parts, index);
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static string GetField(string[] parts, int index)
        => index >= 0 && index < parts.Length
            ? parts[index].Trim().TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000')
            : string.Empty;

    private static int ParseInt(string text, string name)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"第 {name} 列：值无效（{text}）。");
        return value;
    }

    private static int ParsePositiveInt(string text, string name)
    {
        var value = ParseInt(text, name);
        if (value <= 0)
            throw new FormatException($"第 {name} 列：必须大于 0（{text}）。");
        return value;
    }

    private static int? ParseNullableInt(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        return ParseInt(text, name);
    }

    private static int? ParseNullableNonNegativeInt(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var value = ParseInt(text, name);
        if (value < 0)
            throw new FormatException($"第 {name} 列：不能为负数（{text}）。");
        return value;
    }

    private static double? ParseNullableNonNegativeDouble(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var value = ParseDouble(text, name);
        if (value < 0)
            throw new FormatException($"第 {name} 列：不能为负数（{text}）。");
        return value;
    }

    private static double? ParseVelocityDurationSeconds(
        string[] parts,
        Dictionary<string, int> map,
        string secondsName,
        string shortSecondsName,
        string millisecondsName,
        string shortMillisecondsName)
    {
        if (TryGetFieldByName(parts, map, secondsName, out var secondsText)
            || TryGetFieldByName(parts, map, shortSecondsName, out secondsText))
        {
            return ParseNullableNonNegativeDouble(secondsText, secondsName);
        }

        if (TryGetFieldByName(parts, map, millisecondsName, out var millisecondsText)
            || TryGetFieldByName(parts, map, shortMillisecondsName, out millisecondsText))
        {
            var milliseconds = ParseNullableNonNegativeDouble(millisecondsText, millisecondsName);
            return milliseconds / 1000.0;
        }

        return null;
    }

    private static double ParseDouble(string text, string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"第 {name} 列：值无效（{text}）。");
        return value;
    }

    private static double ParsePositiveDouble(string text, string name)
    {
        var value = ParseDouble(text, name);
        if (value <= 0)
            throw new FormatException($"第 {name} 列：必须大于 0（{text}）。");
        return value;
    }

    private static ushort ParseUshortOrDefault(string text, ushort defaultValue, string name)
        => string.IsNullOrWhiteSpace(text) ? defaultValue : ParseUshort(text, name);

    private static byte ParseByteOrDefault(string text, byte defaultValue, string name)
        => string.IsNullOrWhiteSpace(text) ? defaultValue : ParseByte(text, name);

    private static bool TryParseByte(string s, out byte value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static byte ParseByte(string s, string name)
    {
        if (TryParseByte(s, out var value))
            return value;
        throw new FormatException($"第 {name} 列：值无效（{s}）。");
    }

    private static ushort ParseUshort(string s, string name)
    {
        try
        {
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ushort.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            return ushort.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatException($"第 {name} 列：值无效（{s}）。");
        }
    }

    private static TestMode? ParseTestModeOrNull(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (Enum.TryParse<TestMode>(text, true, out var mode))
            return mode;

        return text.Trim() switch
        {
            "速度" => TestMode.Velocity,
            "位置" => TestMode.Position,
            "力矩" => TestMode.Torque,
            _ => throw new FormatException($"第 Mode 列：值无效（{text}）。")
        };
    }

    private static VelocityMotionMode? ParseVelocityMotionModeOrNull(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (Enum.TryParse<VelocityMotionMode>(text, true, out var mode))
            return mode;

        return text.Trim() switch
        {
            "正反转" => VelocityMotionMode.Bidirectional,
            "单方向" => VelocityMotionMode.SingleDirection,
            _ => throw new FormatException($"第 VelocityMotionMode 列：值无效（{text}）。")
        };
    }

    /// <summary>解析 CSV 行，支持带引号字段。</summary>
    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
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

    private static string FormatInt(int value)
        => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatByte(byte value)
        => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatUshort(ushort value)
        => value.ToString(CultureInfo.InvariantCulture);

    private static string FormatRegister(ushort value)
        => $"0x{value:X4}";

    private static string FormatDouble(double value)
        => value.ToString("G17", CultureInfo.InvariantCulture);

    private static string FormatDurationHours(double value)
        => value.ToString("F4", CultureInfo.InvariantCulture);

    private static string FormatNullableDouble(double? value)
        => value.HasValue ? FormatDouble(value.Value) : string.Empty;

    private static string FormatNullableInt(int? value)
        => value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static string FormatEnum<TEnum>(TEnum? value)
        where TEnum : struct, Enum
        => value?.ToString() ?? string.Empty;

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var needsQuotes = value.Contains(',') || value.Contains('"') || value.Contains('\r') || value.Contains('\n');
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
