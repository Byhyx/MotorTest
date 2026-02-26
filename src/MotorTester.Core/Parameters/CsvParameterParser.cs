namespace MotorTester.Core.Parameters;

/// <summary>从 CSV 文件加载参数定义</summary>
public static class CsvParameterParser
{
    /// <summary>
    /// 解析 CSV 文件，返回参数定义列表。
    /// 文件不存在或格式错误时抛出异常。
    /// </summary>
    public static IReadOnlyList<ParameterDefinition> Parse(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"参数表文件未找到: {filePath}");

        var lines = File.ReadAllLines(filePath);
        if (lines.Length < 2)
            throw new InvalidDataException("参数表文件内容为空或缺少数据行");

        var result = new List<ParameterDefinition>();
        // 跳过表头（第0行）
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var cols = SplitCsvLine(line);
            if (cols.Length < 10)
                throw new InvalidDataException($"第 {i + 1} 行列数不足（期望10列）: {line}");

            result.Add(ParseRow(cols, i + 1));
        }

        return result;
    }

    private static ParameterDefinition ParseRow(string[] cols, int lineNumber)
    {
        if (!TryParseHexOrDec(cols[0], out long indexLong))
            throw new InvalidDataException($"第 {lineNumber} 行 Index 无效: {cols[0]}");
        if (!TryParseHexOrDec(cols[1], out long subLong))
            throw new InvalidDataException($"第 {lineNumber} 行 SubIndex 无效: {cols[1]}");

        return new ParameterDefinition
        {
            Index        = (ushort)indexLong,
            SubIndex     = (byte)subLong,
            Name         = cols[2].Trim(),
            DataType     = ParseDataType(cols[3].Trim(), lineNumber),
            Access       = ParseAccess(cols[4].Trim(), lineNumber),
            Effect       = ParseEffect(cols[5].Trim(), lineNumber),
            MinValue     = ParseOptionalLong(cols[6]),
            MaxValue     = ParseOptionalLong(cols[7]),
            DefaultValue = ParseOptionalLong(cols[8]),
            Unit         = cols[9].Trim(),
        };
    }

    private static ParameterDataType ParseDataType(string s, int line) => s.ToLowerInvariant() switch
    {
        "int8"   => ParameterDataType.Int8,
        "uint8"  => ParameterDataType.UInt8,
        "int16"  => ParameterDataType.Int16,
        "uint16" => ParameterDataType.UInt16,
        "int32"  => ParameterDataType.Int32,
        "uint32" => ParameterDataType.UInt32,
        _ => throw new InvalidDataException($"第 {line} 行 DataType 无效: {s}")
    };

    private static ParameterAccess ParseAccess(string s, int line) => s.ToUpperInvariant() switch
    {
        "RO" => ParameterAccess.ReadOnly,
        "WO" => ParameterAccess.WriteOnly,
        "RW" => ParameterAccess.ReadWrite,
        _ => throw new InvalidDataException($"第 {line} 行 Access 无效: {s}")
    };

    private static ParameterEffect ParseEffect(string s, int line) => s.ToLowerInvariant() switch
    {
        "immediate"   => ParameterEffect.Immediate,
        "powercycle"  => ParameterEffect.PowerCycle,
        _ => throw new InvalidDataException($"第 {line} 行 Effect 无效: {s}")
    };

    private static long? ParseOptionalLong(string s)
    {
        s = s.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return TryParseHexOrDec(s, out long v) ? v : null;
    }

    private static bool TryParseHexOrDec(string s, out long value)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        return long.TryParse(s, out value);
    }

    /// <summary>简单 CSV 行分割，支持双引号包裹的字段</summary>
    private static string[] SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                { current.Append('"'); i++; }
                else
                { inQuotes = !inQuotes; }
            }
            else if (c == ',' && !inQuotes)
            { fields.Add(current.ToString()); current.Clear(); }
            else
            { current.Append(c); }
        }
        fields.Add(current.ToString());
        return [.. fields];
    }
}
