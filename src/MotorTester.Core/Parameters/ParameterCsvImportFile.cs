using System.Globalization;
using System.Text;

namespace MotorTester.Core.Parameters;

/// <summary>参数导入 CSV 中的一行（地址、子索引、原始值文本、可选第二值文本）。</summary>
public readonly record struct ParameterCsvImportRow(ushort Index, byte SubIndex, string ValueText, string ValueText2 = "")
{
    /// <summary>第二值列缺失或为空时回退使用第一值列。</summary>
    public string EffectiveValueText2 => string.IsNullOrWhiteSpace(ValueText2) ? ValueText : ValueText2;
}

/// <summary>
/// 参数导入 CSV 解析器（与参数管理页面导入格式一致）：
/// - 表头必须包含“地址”和“值”列（忽略大小写，支持 address/value 别名）；
/// - 可选“值2/value2”列用于 EEPROM 测试的双值交替写入；
/// - 地址默认按十六进制解析，支持 0x 前缀、: 或 / 分隔子索引；
/// - 值支持十进制与 0x 十六进制；
/// - 自动识别 UTF-8 / GB18030 编码。
/// </summary>
public static class ParameterCsvImportFile
{
    public static List<ParameterCsvImportRow> Parse(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidDataException("导入路径为空");
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV 文件不存在: {filePath}");

        var lines = ReadAllLinesWithEncodingFallback(filePath)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count < 2)
            throw new InvalidDataException("CSV 至少需要表头和 1 行数据");

        var header = ParseCsvLine(lines[0]).Select(NormalizeHeader).ToArray();
        int addrCol = FindHeaderColumn(header, "地址", "address");
        int valueCol = FindHeaderColumn(header, "值", "value");
        if (addrCol < 0 || valueCol < 0)
            throw new InvalidDataException("CSV 表头必须包含“地址”和“值”列");
        int value2Col = FindHeaderColumn(header, "值2", "value2");

        var rows = new List<ParameterCsvImportRow>();
        for (int i = 1; i < lines.Count; i++)
        {
            var cols = ParseCsvLine(lines[i]);
            string addressText = GetColumn(cols, addrCol).Trim();
            string valueText = GetColumn(cols, valueCol).Trim();
            string value2Text = value2Col >= 0 ? GetColumn(cols, value2Col).Trim() : "";

            if (string.IsNullOrWhiteSpace(addressText))
                continue;

            if (!TryParseAddress(addressText, out ushort index, out byte subIndex))
                continue;

            rows.Add(new ParameterCsvImportRow(index, subIndex, valueText, value2Text));
        }

        return rows;
    }

    /// <summary>解析值文本（十进制或 0x 十六进制）。</summary>
    public static bool TryParseValue(string text, out long value)
    {
        text = text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return false;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseAddress(string text, out ushort index, out byte subIndex)
    {
        index = 0;
        subIndex = 0;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim().Replace("：", ":").Replace("/", ":");
        var parts = normalized.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
            return false;

        if (!TryParseAddressPart(parts[0], out var idx) || idx > ushort.MaxValue)
            return false;

        if (parts.Length == 2)
        {
            if (!TryParseAddressPart(parts[1], out var sub) || sub > byte.MaxValue)
                return false;
            subIndex = (byte)sub;
        }

        index = (ushort)idx;
        return true;
    }

    private static bool TryParseAddressPart(string text, out uint value)
    {
        value = 0;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        // 地址字段默认按十六进制解析（兼容 HJ14 模板中的 2002/605A 写法）
        if (uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            return true;

        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static int FindHeaderColumn(string[] header, params string[] aliases)
    {
        for (int i = 0; i < header.Length; i++)
        {
            if (aliases.Any(a => header[i].Equals(a, StringComparison.OrdinalIgnoreCase)))
                return i;
        }
        return -1;
    }

    private static string NormalizeHeader(string text)
        => text.Trim().TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000');

    private static string GetColumn(string[] cols, int index)
        => index >= 0 && index < cols.Length ? cols[index] : "";

    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }

    private static string[] ReadAllLinesWithEncodingFallback(string filePath)
    {
        var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
            return [];

        if (TryDecode(bytes, utf8Strict, out var utf8Text))
            return SplitLines(utf8Text);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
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
