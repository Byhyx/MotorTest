using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MotorTester.Updater;

internal static class Program
{
    private static readonly string[] PreserveFiles =
    [
        "config/appsettings.yaml",
        "data/parameters.csv",
    ];

    private static readonly string[] PreserveDirectories =
    [
        "persist",
        "logs",
    ];

    private static async Task<int> Main(string[] args)
    {
        var options = UpdaterOptions.Parse(args);
        if (options is null)
            return 1;

        var logDirectory = string.IsNullOrWhiteSpace(options.LogDirectory)
            ? Path.Combine(options.TargetDirectory, "logs", "update")
            : options.LogDirectory;
        var logPath = Path.Combine(logDirectory, $"updater_{DateTime.Now:yyyyMMdd_HHmmss}.log");

        void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(logDirectory);
                File.AppendAllText(logPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}",
                    new UTF8Encoding(false));
            }
            catch
            {
                // 日志写入失败不影响更新主流程
            }
        }

        Log($"MotorTester.Updater 开始: pid={options.Pid}, staging={options.StagingDirectory}, " +
            $"target={options.TargetDirectory}, exe={options.MainExeName}, version={options.Version}");

        try
        {
            if (!await WaitForProcessExitAsync(options.Pid, TimeSpan.FromSeconds(60)))
            {
                Log("等待主进程退出超时（60 秒），取消更新，未修改任何文件。");
                return 2;
            }

            if (!Directory.Exists(options.StagingDirectory))
                throw new DirectoryNotFoundException($"暂存目录不存在: {options.StagingDirectory}");
            if (!Directory.Exists(options.TargetDirectory))
                throw new DirectoryNotFoundException($"目标目录不存在: {options.TargetDirectory}");

            var backupDirectory = Path.Combine(
                options.TargetDirectory, "persist", "update",
                $"backup_{DateTime.Now:yyyyMMdd_HHmmss}");
            var processed = new List<(string TargetPath, string? BackupPath)>();
            int copied = 0;
            int skipped = 0;

            try
            {
                foreach (var sourcePath in Directory.EnumerateFiles(
                             options.StagingDirectory, "*", SearchOption.AllDirectories))
                {
                    var relativePath = Path.GetRelativePath(options.StagingDirectory, sourcePath);
                    var normalized = relativePath.Replace('\\', '/');

                    if (IsPreserved(relativePath))
                    {
                        var targetPath = Path.Combine(options.TargetDirectory, relativePath);
                        if (!File.Exists(targetPath))
                        {
                            CopyFile(sourcePath, targetPath);
                            processed.Add((targetPath, null));
                            Log($"[补齐缺失默认文件] {normalized}");
                            copied++;
                        }
                        else
                        {
                            Log($"[保留用户文件] {normalized}");
                            skipped++;
                        }
                        continue;
                    }

                    var destination = Path.Combine(options.TargetDirectory, relativePath);
                    string? backupPath = null;
                    if (File.Exists(destination))
                    {
                        backupPath = Path.Combine(backupDirectory, relativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                        File.Copy(destination, backupPath, overwrite: true);
                    }

                    CopyFile(sourcePath, destination);
                    processed.Add((destination, backupPath));
                    Log($"[替换] {normalized}{(backupPath is null ? "（新增）" : string.Empty)}");
                    copied++;
                }
            }
            catch
            {
                Log("替换文件过程中出现异常，开始回滚已处理文件...");
                Rollback(processed, Log);
                throw;
            }

            TryDeleteDirectory(backupDirectory);
            Log($"更新完成: 替换/新增 {copied} 个文件，保留 {skipped} 个用户文件。");

            var mainExePath = Path.Combine(options.TargetDirectory, options.MainExeName);
            if (!File.Exists(mainExePath))
                throw new FileNotFoundException($"主程序不存在，无法重启: {mainExePath}");

            StartProcess(mainExePath, options.TargetDirectory, null, Log);
            Log("已启动新版本主程序，更新器退出。");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"更新失败: {ex}");
            var mainExePath = Path.Combine(options.TargetDirectory, options.MainExeName);
            if (File.Exists(mainExePath))
            {
                try
                {
                    StartProcess(mainExePath, options.TargetDirectory, $"--update-failed={logPath}", Log);
                }
                catch (Exception restartEx)
                {
                    Log($"重启旧版本失败: {restartEx}");
                }
            }
            else
            {
                Log("未找到可重启的主程序。");
            }
            return 1;
        }
    }

    private static bool IsPreserved(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        if (PreserveFiles.Any(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase)))
            return true;

        foreach (var dir in PreserveDirectories)
        {
            if (normalized.Equals(dir, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void CopyFile(string source, string destination)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.Copy(source, destination, overwrite: true);
    }

    private static void Rollback(List<(string TargetPath, string? BackupPath)> processed, Action<string> log)
    {
        for (int i = processed.Count - 1; i >= 0; i--)
        {
            var (targetPath, backupPath) = processed[i];
            try
            {
                if (backupPath is not null && File.Exists(backupPath))
                {
                    CopyFile(backupPath, targetPath);
                    log($"[回滚] {targetPath}");
                }
                else if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                    log($"[回滚删除] {targetPath}");
                }
            }
            catch (Exception ex)
            {
                log($"[回滚失败] {targetPath}: {ex.Message}");
            }
        }
    }

    private static async Task<bool> WaitForProcessExitAsync(int processId, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited)
                    return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch
            {
                // 继续等待
            }

            await Task.Delay(200);
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static void StartProcess(string exePath, string workingDirectory, string? extraArgument, Action<string> log)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };
        if (!string.IsNullOrWhiteSpace(extraArgument))
            psi.ArgumentList.Add(extraArgument);

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动进程: {exePath}");
        log($"已启动进程: {exePath} (PID={process.Id})");
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 清理失败忽略
        }
    }

    private sealed record UpdaterOptions(
        int Pid,
        string StagingDirectory,
        string TargetDirectory,
        string MainExeName,
        string Version,
        string? LogDirectory)
    {
        public static UpdaterOptions? Parse(string[] args)
        {
            int pid = 0;
            string staging = "";
            string target = "";
            string exe = "";
            string version = "";
            string? logDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                var key = args[i];
                if (i + 1 >= args.Length)
                    return null;
                var value = args[++i];
                switch (key)
                {
                    case "--pid":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid))
                            return null;
                        break;
                    case "--staging":
                        staging = value;
                        break;
                    case "--target":
                        target = value;
                        break;
                    case "--exe":
                        exe = value;
                        break;
                    case "--version":
                        version = value;
                        break;
                    case "--log-dir":
                        logDir = value;
                        break;
                    default:
                        return null;
                }
            }

            if (pid <= 0 || string.IsNullOrWhiteSpace(staging)
                || string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(exe))
                return null;

            return new UpdaterOptions(pid, staging, target, exe, version, logDir);
        }
    }
}
