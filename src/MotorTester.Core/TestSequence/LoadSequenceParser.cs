using System.Globalization;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 解析负载序列 CSV 文件。
/// 新格式：Step,SlaveId,Register,Value,DurationS,Description
/// 兼容旧格式：Step,Register,Value,DurationS,Description（默认 SlaveId=1）
/// Register/Value/SlaveId 支持十六进制（0x 前缀）或十进制。
/// </summary>
public static class LoadSequenceParser
{
    public static List<LoadSequenceStep> ParseCsv(string filePath)
    {
        var steps = new List<LoadSequenceStep>();
        var lines = File.ReadAllLines(filePath);

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith("Step", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = ParseCsvLine(trimmed);
            if (parts.Length < 4)
                throw new FormatException($"格式错误（至少需要 4 列）: {line}");

            steps.Add(ParseStep(parts));
        }

        if (steps.Count == 0)
            throw new InvalidDataException("负载序列文件中没有有效步骤");

        return steps;
    }

    private static LoadSequenceStep ParseStep(string[] parts)
    {
        // 新格式：Step,SlaveId,Register,Value,DurationS,Description
        if (parts.Length >= 5 && TryParseByte(parts[1].Trim(), out var slaveId))
        {
            if (slaveId == 0)
                slaveId = 1;

            return new LoadSequenceStep
            {
                StepIndex = int.Parse(parts[0].Trim(), CultureInfo.InvariantCulture),
                SlaveId = slaveId,
                Register = ParseUshort(parts[2].Trim()),
                Value = ParseUshort(parts[3].Trim()),
                DurationS = int.Parse(parts[4].Trim(), CultureInfo.InvariantCulture),
                Description = parts.Length > 5 ? parts[5].Trim() : string.Empty
            };
        }

        // 旧格式：Step,Register,Value,DurationS,Description
        return new LoadSequenceStep
        {
            StepIndex = int.Parse(parts[0].Trim(), CultureInfo.InvariantCulture),
            SlaveId = 1,
            Register = ParseUshort(parts[1].Trim()),
            Value = ParseUshort(parts[2].Trim()),
            DurationS = int.Parse(parts[3].Trim(), CultureInfo.InvariantCulture),
            Description = parts.Length > 4 ? parts[4].Trim() : string.Empty
        };
    }

    private static bool TryParseByte(string s, out byte value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return byte.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static ushort ParseUshort(string s)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        return ushort.Parse(s, NumberStyles.Integer, CultureInfo.InvariantCulture);
    }

    /// <summary>解析 CSV 行，支持带引号字段</summary>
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
}
