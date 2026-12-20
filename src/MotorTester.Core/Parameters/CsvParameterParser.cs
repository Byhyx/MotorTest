using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace MotorTester.Core.Parameters;

/// <summary>从 CSV 文件加载参数定义</summary>
public static class CsvParameterParser
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static CsvParameterParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// 解析 CSV 文件，返回参数定义列表。
    /// 文件不存在或格式错误时抛出异常。
    /// </summary>
    public static IReadOnlyList<ParameterDefinition> Parse(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"参数表文件未找到: {filePath}");

        var result = new List<ParameterDefinition>();
        var encoding = DetectEncoding(filePath);

        try
        {
            using var parser = new TextFieldParser(filePath, encoding)
            {
                TextFieldType = FieldType.Delimited,
                HasFieldsEnclosedInQuotes = true,
                TrimWhiteSpace = false
            };
            parser.SetDelimiters(",");

            if (parser.EndOfData)
                throw new InvalidDataException("参数表文件内容为空或缺少数据行");

            _ = parser.ReadFields(); // header

            while (!parser.EndOfData)
            {
                var cols = parser.ReadFields() ?? [];
                if (cols.Length == 0 || cols.All(string.IsNullOrWhiteSpace))
                    continue;

                int lineNumber = (int)parser.LineNumber;
                result.Add(ParseRow(cols, lineNumber));
            }
        }
        catch (MalformedLineException ex)
        {
            throw new InvalidDataException($"CSV 格式错误（行 {ex.LineNumber}）: {ex.Message}", ex);
        }

        return result;
    }

    private static ParameterDefinition ParseRow(string[] cols, int lineNumber)
    {
        string indexText = GetColumn(cols, 0);
        string subIndexText = GetColumn(cols, 1);

        if (!TryParseHexOrDec(indexText, out long indexLong))
            throw new InvalidDataException($"第 {lineNumber} 行 Index 无效: {indexText}");
        if (!TryParseHexOrDec(subIndexText, out long subLong))
            throw new InvalidDataException($"第 {lineNumber} 行 SubIndex 无效: {subIndexText}");

        string name = GetColumn(cols, 2).Trim();
        string dataTypeText = GetColumn(cols, 3).Trim();
        string accessText = GetColumn(cols, 4).Trim();
        string effectText = GetColumn(cols, 5).Trim();
        string category = GetColumn(cols, 10).Trim();

        string remark = cols.Length > 11
            ? string.Join(",", cols.Skip(11)).Trim()
            : "";

        return new ParameterDefinition
        {
            Index        = (ushort)indexLong,
            SubIndex     = (byte)subLong,
            Name         = string.IsNullOrWhiteSpace(name) ? $"0x{indexLong:X4}" : name,
            DataType     = ParseDataType(dataTypeText, lineNumber),
            Access       = ParseAccess(accessText, lineNumber),
            Effect       = ParseEffect(effectText, lineNumber),
            MinValue     = ParseOptionalLong(GetColumn(cols, 6)),
            MaxValue     = ParseOptionalLong(GetColumn(cols, 7)),
            DefaultValue = ParseOptionalLong(GetColumn(cols, 8)),
            Unit         = GetColumn(cols, 9).Trim(),
            Category     = category,
            Remark       = remark,
        };
    }

    private static ParameterDataType ParseDataType(string s, int line)
    {
        if (string.IsNullOrWhiteSpace(s))
            return ParameterDataType.Int32;

        string normalized = s.Trim().ToLowerInvariant().Replace(" ", "");
        return normalized switch
        {
            "int8"  or "i8"  or "s8"  => ParameterDataType.Int8,
            "uint8" or "u8"           => ParameterDataType.UInt8,
            "int16" or "i16" or "s16" => ParameterDataType.Int16,
            "uint16" or "u16"         => ParameterDataType.UInt16,
            "int32" or "i32" or "s32" => ParameterDataType.Int32,
            "uint32" or "u32"         => ParameterDataType.UInt32,
            _ => throw new InvalidDataException($"第 {line} 行 DataType 无效: {s}")
        };
    }

    private static ParameterAccess ParseAccess(string s, int line)
    {
        if (string.IsNullOrWhiteSpace(s))
            return ParameterAccess.ReadWrite;

        string normalized = s.Trim().ToUpperInvariant().Replace(" ", "");
        return normalized switch
        {
            "RO" or "R" or "READONLY"  => ParameterAccess.ReadOnly,
            "WO" or "W" or "WRITEONLY" => ParameterAccess.WriteOnly,
            "RW" or "R/W" or "READWRITE" => ParameterAccess.ReadWrite,
            _ => throw new InvalidDataException($"第 {line} 行 Access 无效: {s}")
        };
    }

    private static ParameterEffect ParseEffect(string s, int line)
    {
        if (string.IsNullOrWhiteSpace(s))
            return ParameterEffect.Immediate;

        string normalized = s.Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        return normalized switch
        {
            "immediate" or "instant" => ParameterEffect.Immediate,
            "powercycle" or "poweron" => ParameterEffect.PowerCycle,
            _ => throw new InvalidDataException($"第 {line} 行 Effect 无效: {s}")
        };
    }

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
            return long.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static string GetColumn(string[] cols, int index) => index < cols.Length ? cols[index] : "";

    private static Encoding DetectEncoding(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Utf8Strict;

        try
        {
            _ = Utf8Strict.GetString(bytes);
            return Utf8Strict;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030");
        }
    }
}
