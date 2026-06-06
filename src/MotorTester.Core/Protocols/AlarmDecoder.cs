using System.Globalization;

namespace MotorTester.Core.Protocols;

/// <summary>报警码解码，从 CSV 文件加载报警码映射表。</summary>
public static class AlarmDecoder
{
    private static Dictionary<uint, string> _map = [];

    /// <summary>从 CSV 文件加载报警码映射（序号列为十进制报警码，报警内容为描述）</summary>
    public static void LoadFromCsv(string filePath)
    {
        var map = new Dictionary<uint, string>();
        try
        {
            foreach (var line in File.ReadLines(filePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = line.Split(',');
                if (parts.Length < 2) continue;
                if (!uint.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                    continue;
                var desc = parts[1].Trim().Trim('"');
                if (!string.IsNullOrEmpty(desc))
                    map[code] = desc;
            }
        }
        catch
        {
            // 文件不存在或格式错误，保持空映射
        }
        _map = map;
    }

    public static string Decode(uint code)
        => code == 0 ? "无" : code.ToString();

    public static string GetDescription(uint code)
        => code == 0 ? string.Empty : _map.TryGetValue(code, out var desc) ? desc : string.Empty;
}
