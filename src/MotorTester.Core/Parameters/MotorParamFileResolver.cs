using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MotorTester.Core.Parameters;

/// <summary>电机参数 CSV 中的一条参数。</summary>
public readonly record struct MotorParamEntry(ushort Index, byte SubIndex, int Value, string Name);

/// <summary>站号对应的参数文件解析结果。</summary>
public sealed record MotorParamFileResolution(string DefaultDirectory, string? MatchedFilePath);

/// <summary>
/// 咖啡亭电机参数文件解析：
/// - 站ID-1-7 / 站ID-8-14 两个分组目录；
/// - HJM52 电机（站 5~7、12~14）位于减速比子目录；
/// - HJM60 电机（站 1~4、8~11）位于分组根目录。
/// 文件按名称后缀 J{站号}.csv 匹配，避免 J1 误匹配 J10/J11。
/// </summary>
public sealed class MotorParamFileResolver
{
    public const string GroupFolder1To7 = "站ID-1-7";
    public const string GroupFolder8To14 = "站ID-8-14";

    static MotorParamFileResolver()
    {
        // WPS/Excel 常以 GB18030(ANSI) 保存 CSV
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public MotorParamFileResolver(string rootDirectory)
    {
        RootDirectory = rootDirectory;
    }

    public string RootDirectory { get; }

    public bool Exists => Directory.Exists(RootDirectory);

    /// <summary>扫描所有减速比子目录名（如 HJM52-81比、HJM52-101比）。</summary>
    public IReadOnlyList<string> GetReductionRatios()
    {
        var ratios = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Exists) return [];

        foreach (var group in new[] { GroupFolder1To7, GroupFolder8To14 })
        {
            var groupPath = Path.Combine(RootDirectory, group);
            if (!Directory.Exists(groupPath)) continue;

            foreach (var dir in Directory.EnumerateDirectories(groupPath))
                ratios.Add(Path.GetFileName(dir));
        }

        return ratios.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>判断站号是否属于 HJM52 电机（使用减速比子目录）。</summary>
    public static bool IsHjm52Station(byte nodeId) => nodeId is (>= 5 and <= 7) or (>= 12 and <= 14);

    /// <summary>
    /// 解析站号对应的默认目录与匹配的 CSV 文件。
    /// </summary>
    public MotorParamFileResolution ResolveForStation(byte nodeId, string? reductionRatio)
    {
        string? groupFolder = nodeId switch
        {
            >= 1 and <= 7 => GroupFolder1To7,
            >= 8 and <= 14 => GroupFolder8To14,
            _ => null
        };

        if (groupFolder is null)
            return new MotorParamFileResolution(RootDirectory, null);

        var groupPath = Path.Combine(RootDirectory, groupFolder);
        var ratioPath = string.IsNullOrWhiteSpace(reductionRatio)
            ? null
            : Path.Combine(groupPath, reductionRatio);

        var isHjm52 = IsHjm52Station(nodeId);
        var defaultDir = isHjm52 && ratioPath is not null && Directory.Exists(ratioPath)
            ? ratioPath
            : Directory.Exists(groupPath) ? groupPath : RootDirectory;

        var filePattern = new Regex($@"(^|[-_])J{nodeId}\.csv$", RegexOptions.IgnoreCase);

        var searchDirs = new List<string>();
        if (isHjm52 && Directory.Exists(groupPath))
        {
            if (ratioPath is not null && Directory.Exists(ratioPath))
            {
                searchDirs.Add(ratioPath);
            }
            else
            {
                // 未选择减速比时，遍历所有减速比目录
                searchDirs.AddRange(Directory.EnumerateDirectories(groupPath));
            }
        }
        else if (ratioPath is not null && Directory.Exists(ratioPath))
        {
            searchDirs.Add(ratioPath);
        }

        if (Directory.Exists(groupPath))
            searchDirs.Add(groupPath);

        foreach (var dir in searchDirs)
        {
            var matched = Directory.EnumerateFiles(dir, "*.csv", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path => filePattern.IsMatch(Path.GetFileName(path)));
            if (matched is not null)
                return new MotorParamFileResolution(defaultDir, matched);
        }

        return new MotorParamFileResolution(defaultDir, null);
    }

    /// <summary>解析“地址,值,名称”格式的 CSV（自动识别 UTF-8/GB18030）。</summary>
    public static IReadOnlyList<MotorParamEntry> ParseCsv(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"参数文件不存在：{filePath}", filePath);

        return ParseCsvContent(ReadAllTextAutoEncoding(filePath));
    }

    public static IReadOnlyList<MotorParamEntry> ParseCsvContent(string content)
    {
        var entries = new List<MotorParamEntry>();
        using var reader = new StringReader(content);

        string? line;
        var lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            var trimmed = line.Trim().TrimStart('\uFEFF');
            if (trimmed.Length == 0) continue;

            var parts = trimmed.Split(',');
            if (parts.Length < 2) continue;

            var addressText = parts[0].Trim();
            var valueText = parts[1].Trim();
            var name = parts.Length > 2 ? parts[2].Trim() : string.Empty;

            // 跳过表头
            if (addressText.Equals("地址", StringComparison.Ordinal) ||
                addressText.Equals("Address", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (addressText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                addressText = addressText[2..];

            byte subIndex = 0;
            var addressParts = addressText.Split(':');
            if (addressParts.Length == 2)
            {
                addressText = addressParts[0].Trim();
                if (!byte.TryParse(addressParts[1].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out subIndex))
                    throw new FormatException($"第 {lineNumber} 行子索引无效：{line}");
            }

            if (!ushort.TryParse(addressText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var index))
                throw new FormatException($"第 {lineNumber} 行地址无效：{line}");

            if (!int.TryParse(valueText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                throw new FormatException($"第 {lineNumber} 行数值无效：{line}");

            entries.Add(new MotorParamEntry(index, subIndex, value, name));
        }

        return entries;
    }

    private static string ReadAllTextAutoEncoding(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }
}
