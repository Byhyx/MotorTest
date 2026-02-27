using System.Globalization;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 解析负载序列 CSV 文件
/// 格式：Step,Register,Value,DurationS,Description
/// Register 支持十六进制（0x0100）或十进制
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
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#') || trimmed.StartsWith("Step"))
                continue;

            var parts = trimmed.Split(',');
            if (parts.Length < 4)
                throw new FormatException($"格式错误（需要至少4列）：{line}");

            steps.Add(new LoadSequenceStep
            {
                StepIndex   = int.Parse(parts[0].Trim()),
                Register    = ParseUshort(parts[1].Trim()),
                Value       = ParseUshort(parts[2].Trim()),
                DurationS   = int.Parse(parts[3].Trim()),
                Description = parts.Length > 4 ? parts[4].Trim() : ""
            });
        }

        if (steps.Count == 0)
            throw new InvalidDataException("负载序列文件中没有有效步骤");

        return steps;
    }

    private static ushort ParseUshort(string s)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.Parse(s[2..], NumberStyles.HexNumber);
        return ushort.Parse(s);
    }
}
