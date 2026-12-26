using System.Globalization;

namespace MotorTester.Wpf.Services;

/// <summary>当前软件版本与 GitHub Release 版本号解析/比较。</summary>
public static class AppVersion
{
    public static Version Current { get; } = ResolveCurrent();

    public static string CurrentText => Format(Current);

    private static Version ResolveCurrent()
    {
        var version = typeof(AppVersion).Assembly.GetName().Version;
        return Normalize(version ?? new Version(1, 0, 0));
    }

    public static Version Normalize(Version version)
        => new(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build),
            Math.Max(0, version.Revision));

    public static string Format(Version version)
    {
        var normalized = Normalize(version);
        return normalized.Revision > 0
            ? $"{normalized.Major}.{normalized.Minor}.{normalized.Build}.{normalized.Revision}"
            : $"{normalized.Major}.{normalized.Minor}.{normalized.Build}";
    }

    /// <summary>解析 Release Tag（如 v1.0.3 或 1.0.3），忽略预发布后缀。</summary>
    public static bool TryParseTagVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        var suffixIndex = text.IndexOfAny(['-', '+']);
        if (suffixIndex >= 0)
            text = text[..suffixIndex];

        if (!Version.TryParse(text, out var parsed))
            return false;

        version = Normalize(parsed);
        return version.Major > 0;
    }

    public static bool IsNewer(Version latest, Version current)
        => Normalize(latest).CompareTo(Normalize(current)) > 0;

    public static string FormatInvariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
