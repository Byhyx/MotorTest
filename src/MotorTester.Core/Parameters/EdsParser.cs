namespace MotorTester.Core.Parameters;

/// <summary>EDS 文件解析器（INI 格式，CANopen 标准）</summary>
public static class EdsParser
{
    /// <summary>解析 EDS 文件，返回参数定义列表</summary>
    public static IReadOnlyList<ParameterDefinition> Parse(string filePath)
    {
        var lines = File.ReadAllLines(filePath);
        var sections = ParseSections(lines);
        return BuildDefinitions(sections);
    }

    private static Dictionary<string, Dictionary<string, string>> ParseSections(string[] lines)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        string? currentSection = null;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.StartsWith(';') || line.StartsWith('#') || line.Length == 0) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                result[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            else if (currentSection is not null)
            {
                var eq = line.IndexOf('=');
                if (eq > 0)
                {
                    var key = line[..eq].Trim();
                    var val = line[(eq + 1)..].Trim();
                    // 去掉行尾注释
                    var semi = val.IndexOf(';');
                    if (semi >= 0) val = val[..semi].Trim();
                    result[currentSection][key] = val;
                }
            }
        }
        return result;
    }

    private static IReadOnlyList<ParameterDefinition> BuildDefinitions(
        Dictionary<string, Dictionary<string, string>> sections)
    {
        var result = new List<ParameterDefinition>();

        foreach (var (sectionName, fields) in sections)
        {
            // 匹配 [XXXX] 或 [XXXXsubY] 格式
            if (!TryParseAddress(sectionName, out ushort index, out byte sub)) continue;

            // 跳过非参数条目（ObjectType != 7=VAR 的复杂对象头）
            if (fields.TryGetValue("ObjectType", out var objType))
            {
                var ot = ParseHexOrDec(objType);
                if (ot != 7 && ot != 0) continue; // 只处理 VAR(7)，0 表示未指定
            }

            var name = fields.TryGetValue("ParameterName", out var n) ? n : $"0x{index:X4}";
            var dataType = ParseDataType(fields.TryGetValue("DataType", out var dt) ? dt : "");
            var access = ParseAccess(fields.TryGetValue("AccessType", out var ac) ? ac : "rw");
            long? defVal = fields.TryGetValue("DefaultValue", out var dv) && dv.Length > 0
                ? ParseHexOrDec(dv) : null;
            long? low = fields.TryGetValue("LowLimit", out var ll) && ll.Length > 0
                ? ParseHexOrDec(ll) : null;
            long? high = fields.TryGetValue("HighLimit", out var hl) && hl.Length > 0
                ? ParseHexOrDec(hl) : null;

            result.Add(new ParameterDefinition
            {
                Index        = index,
                SubIndex     = sub,
                Name         = name,
                DataType     = dataType,
                Access       = access,
                Effect       = ParameterEffect.Immediate,
                DefaultValue = defVal,
                MinValue     = low,
                MaxValue     = high,
            });
        }

        return result.OrderBy(p => p.Index).ThenBy(p => p.SubIndex).ToList();
    }

    private static bool TryParseAddress(string section, out ushort index, out byte sub)
    {
        index = 0; sub = 0;
        // [1800sub1] or [1800Sub1]
        var subIdx = section.IndexOf("sub", StringComparison.OrdinalIgnoreCase);
        if (subIdx > 0)
        {
            if (!ushort.TryParse(section[..subIdx], System.Globalization.NumberStyles.HexNumber, null, out index)) return false;
            if (!byte.TryParse(section[(subIdx + 3)..], System.Globalization.NumberStyles.HexNumber, null, out sub)) return false;
            return true;
        }
        // [1800]
        if (section.Length == 4 && ushort.TryParse(section, System.Globalization.NumberStyles.HexNumber, null, out index))
            return true;
        return false;
    }

    private static ParameterDataType ParseDataType(string dt)
    {
        var v = ParseHexOrDec(dt);
        return v switch
        {
            0x0002 => ParameterDataType.Int8,
            0x0003 => ParameterDataType.Int16,
            0x0004 => ParameterDataType.Int32,
            0x0005 => ParameterDataType.UInt8,
            0x0006 => ParameterDataType.UInt16,
            0x0007 => ParameterDataType.UInt32,
            _ => ParameterDataType.Int32,
        };
    }

    private static ParameterAccess ParseAccess(string ac) => ac.ToLowerInvariant() switch
    {
        "ro" or "const" => ParameterAccess.ReadOnly,
        "wo"            => ParameterAccess.WriteOnly,
        _               => ParameterAccess.ReadWrite,
    };

    private static long ParseHexOrDec(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : 0;
        return long.TryParse(s, out var d) ? d : 0;
    }
}
