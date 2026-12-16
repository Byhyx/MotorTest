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
    {
        if (code == 0) return "无";
        var index = ExtractAlarmIndex(code);
        return _map.ContainsKey(index)
            ? index.ToString(CultureInfo.InvariantCulture)
            : $"0x{index:X}";
    }

    public static string GetDescription(uint code)
    {
        if (code == 0) return string.Empty;
        var index = ExtractAlarmIndex(code);
        return _map.TryGetValue(index, out var desc) ? desc : string.Empty;
    }

    /// <summary>
    /// 从 IEEE 754 NaN-boxing 编码的报警码中提取实际报警编号。
    /// 设备将报警编号编码为 NaN 值的 mantissa（低 23 位）。
    /// 例：0xFF000020 → NaN mantissa = 0x000020 → 报警编号 32
    /// </summary>
    private static uint ExtractAlarmIndex(uint code)
    {
        const uint exponentMask = 0x7F800000;
        const uint mantissaMask = 0x007FFFFF;

        // NaN: 指数全 1 且 mantissa 非零
        if ((code & exponentMask) == exponentMask && (code & mantissaMask) != 0)
            return code & mantissaMask;

        // 非 NaN 则直接返回原值（兼容普通整数编码）
        return code;
    }
}
