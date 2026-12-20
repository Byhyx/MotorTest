using System.IO;

namespace MotorTester.Wpf.Services;

/// <summary>
/// 将旧版本放在程序根目录的配置/数据/持久化文件迁移到 config/、data/、persist/ 新布局。
/// 仅在目标文件不存在时移动，避免覆盖已有配置；任何异常都不应阻止程序启动。
/// </summary>
public static class LegacyLayoutMigrator
{
    private static readonly (string SourceName, string TargetRelativePath)[] FileMappings =
    [
        ("appsettings.yaml", Path.Combine("config", "appsettings.yaml")),
        ("AlarmCode.csv", Path.Combine("config", "AlarmCode.csv")),
        ("parameters.csv", Path.Combine("data", "parameters.csv")),
        ("pdo_mappable_objects.csv", Path.Combine("data", "pdo_mappable_objects.csv")),
        ("tpdo-mapping.json", Path.Combine("data", "mapping", "tpdo-mapping.json")),
        ("kilometer.csv", Path.Combine("persist", "kilometer.csv")),
    ];

    private static readonly (string SourceDir, string TargetRelativeDir)[] DirectoryMappings =
    [
        ("MotorParams", Path.Combine("data", "MotorParams")),
        ("DynamometerTables", Path.Combine("data", "DynamometerTables")),
        ("TestData", Path.Combine("persist", "TestData")),
        ("logs", Path.Combine("persist", "logs")),
    ];

    public static void Migrate(string baseDirectory)
    {
        EnsureDirectory(Path.Combine(baseDirectory, "config"));
        EnsureDirectory(Path.Combine(baseDirectory, "data", "mapping"));
        EnsureDirectory(Path.Combine(baseDirectory, "persist", "nodes"));

        foreach (var (sourceName, targetRelative) in FileMappings)
            TryMoveFile(
                Path.Combine(baseDirectory, sourceName),
                Path.Combine(baseDirectory, targetRelative));

        foreach (var pattern in new[] { "modbus_node_*.yaml", "test_sequence_node_*.yaml" })
        {
            try
            {
                foreach (var source in Directory.EnumerateFiles(baseDirectory, pattern, SearchOption.TopDirectoryOnly))
                {
                    var target = Path.Combine(baseDirectory, "persist", "nodes", Path.GetFileName(source));
                    TryMoveFile(source, target);
                }
            }
            catch
            {
                // 迁移失败不阻塞启动
            }
        }

        foreach (var (sourceDirName, targetRelativeDir) in DirectoryMappings)
        {
            var sourceDir = Path.Combine(baseDirectory, sourceDirName);
            var targetDir = Path.Combine(baseDirectory, targetRelativeDir);
            if (!Directory.Exists(sourceDir))
                continue;

            try
            {
                foreach (var sourceFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(sourceDir, sourceFile);
                    TryMoveFile(sourceFile, Path.Combine(targetDir, relative));
                }

                DeleteEmptyDirectories(sourceDir);
            }
            catch
            {
                // 迁移失败不阻塞启动
            }
        }
    }

    private static void TryMoveFile(string source, string target)
    {
        try
        {
            if (!File.Exists(source) || File.Exists(target))
                return;

            var targetDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDir))
                Directory.CreateDirectory(targetDir);

            File.Move(source, target);
        }
        catch
        {
            // 单文件迁移失败忽略
        }
    }

    private static void DeleteEmptyDirectories(string dir)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories)
                         .OrderByDescending(p => p.Length))
            {
                if (Directory.Exists(sub) && !Directory.EnumerateFileSystemEntries(sub).Any())
                    Directory.Delete(sub);
            }

            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch
        {
            // 清理失败忽略
        }
    }

    private static void EnsureDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch
        {
            // 忽略
        }
    }
}
