using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf.Services;

public sealed record UpdateReleaseInfo(
    Version Version,
    string TagName,
    string VersionText,
    string AssetName,
    string AssetDownloadUrl,
    string ChecksumDownloadUrl);

/// <summary>
/// GitHub Release 自动升级协调器：检查新版本、弹窗确认、下载/ZIP 校验与解压、启动独立更新器。
/// </summary>
public sealed partial class UpdateCoordinator : ObservableObject, IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/Byhyx/MotorTest/releases/latest";
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadOverallTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(30);
    private const int StatusTransientMs = 8000;

    private readonly ILogger<UpdateCoordinator> _logger;
    private readonly IUiDispatcher _dispatcher;
    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private CancellationTokenSource? _statusClearCts;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = string.Empty;

    public bool CanCheck => !IsBusy;
    public string VersionText => $"软件版本 v{AppVersion.CurrentText}";

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCheck));

    public UpdateCoordinator(ILogger<UpdateCoordinator> logger, IUiDispatcher dispatcher)
    {
        _logger = logger;
        _dispatcher = dispatcher;

        _apiClient = CreateHttpClient(ApiTimeout);
        _downloadClient = CreateHttpClient(Timeout.InfiniteTimeSpan);
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            ConnectTimeout = DownloadConnectTimeout,
            AutomaticDecompression = DecompressionMethods.All,
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"MotorTester/{AppVersion.CurrentText}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>启动时自动检查更新；网络失败仅写日志和状态栏短暂提示，不弹窗。</summary>
    public Task CheckOnStartupAsync(Window? owner) => CheckAsync(manual: false, owner);

    /// <summary>手动点击“检查更新”；失败时弹窗显示错误原因。</summary>
    public Task CheckManuallyAsync(Window? owner) => CheckAsync(manual: true, owner);

    private async Task CheckAsync(bool manual, Window? owner)
    {
        if (IsBusy)
        {
            if (manual)
                SetTransientStatus("正在检查更新，请稍候...", 2000);
            return;
        }

        _dispatcher.Invoke(() => IsBusy = true);
        try
        {
            SetStatus("正在检查更新...");
            UpdateReleaseInfo? release;
            try
            {
                release = await FetchLatestReleaseAsync();
            }
            catch (Exception ex)
            {
                LogUpdateError("检查更新失败", ex);
                if (!manual)
                {
                    SetTransientStatus("检查更新失败（可手动重试）", StatusTransientMs);
                    return;
                }

                SetStatus(string.Empty);
                ShowMessage(owner, BuildErrorMessage(ex, "检查更新"), "检查更新失败",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            SetStatus(string.Empty);
            if (release is null)
            {
                if (manual)
                    ShowMessage(owner, $"当前已是最新版本 v{AppVersion.CurrentText}。", "检查更新",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _logger.LogInformation("发现新版本 {Latest}（当前 {Current}）", release.VersionText, AppVersion.CurrentText);
            var prompt =
                $"发现新版本 v{release.VersionText}（当前版本 v{AppVersion.CurrentText}）。\n\n" +
                "是否立即升级？\n升级过程中软件会自动关闭，并在替换完成后重新启动。";
            var answer = ShowMessage(owner, prompt, "发现新版本", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                return;

            await DownloadAndPrepareUpdateAsync(release, owner);
        }
        finally
        {
            _dispatcher.Invoke(() => IsBusy = false);
        }
    }

    private async Task<UpdateReleaseInfo?> FetchLatestReleaseAsync()
    {
        using var timeoutCts = new CancellationTokenSource(ApiTimeout);
        HttpResponseMessage response;
        try
        {
            response = await _apiClient.GetAsync(
                LatestReleaseApiUrl,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested)
        {
            throw new UpdateException("连接 GitHub 超时，请检查网络或系统代理设置后重试。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException(
                $"无法连接 GitHub，请检查网络或系统代理设置后重试。\n详细信息：{ex.Message}", ex);
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            if (statusCode is 403 or 429)
                throw new UpdateException($"GitHub API 访问受限（HTTP {statusCode}，可能触发限流），请稍后重试。");
            if (statusCode == 404)
                throw new UpdateException("未找到可用 Release（仓库暂无发布版本或资源已删除）。");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub 返回错误：HTTP {statusCode} {response.ReasonPhrase}。");

            string json;
            try
            {
                json = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested)
            {
                throw new UpdateException("读取 GitHub 响应超时，请检查网络或系统代理设置后重试。", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new UpdateException($"读取 GitHub 响应失败：{ex.Message}", ex);
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new UpdateException("Release 信息格式无效。", ex);
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("tag_name", out var tagElement)
                    || tagElement.ValueKind != JsonValueKind.String)
                {
                    throw new UpdateException("Release 信息缺少版本号（tag_name）。");
                }

                var tagName = tagElement.GetString() ?? string.Empty;
                if (!AppVersion.TryParseTagVersion(tagName, out var latestVersion))
                    throw new UpdateException($"Release 版本号格式无效：{tagName}");

                if (!AppVersion.IsNewer(latestVersion, AppVersion.Current))
                    return null;

                var versionText = AppVersion.Format(latestVersion);
                var zipName = $"MotorTester_v{versionText}_win-x64.zip";
                var shaName = zipName + ".sha256";
                string? zipUrl = null;
                string? shaUrl = null;

                if (root.TryGetProperty("assets", out var assetsElement)
                    && assetsElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assetsElement.EnumerateArray())
                    {
                        if (asset.ValueKind != JsonValueKind.Object)
                            continue;

                        var name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                            ? n.GetString()
                            : null;
                        var url = asset.TryGetProperty("browser_download_url", out var u)
                                  && u.ValueKind == JsonValueKind.String
                            ? u.GetString()
                            : null;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                            continue;

                        if (string.Equals(name, zipName, StringComparison.OrdinalIgnoreCase))
                            zipUrl = url;
                        else if (string.Equals(name, shaName, StringComparison.OrdinalIgnoreCase))
                            shaUrl = url;
                    }
                }

                if (string.IsNullOrWhiteSpace(zipUrl) || string.IsNullOrWhiteSpace(shaUrl))
                {
                    throw new UpdateException(
                        $"Release 缺少升级包或校验文件（需要 {zipName} 与 {shaName}）。");
                }

                return new UpdateReleaseInfo(latestVersion, tagName, versionText, zipName, zipUrl, shaUrl);
            }
        }
    }

    private async Task DownloadAndPrepareUpdateAsync(UpdateReleaseInfo release, Window? owner)
    {
        var appDirectory = AppContext.BaseDirectory;
        var versionDirectory = Path.Combine(appDirectory, "persist", "update", release.VersionText);
        var packageDirectory = Path.Combine(versionDirectory, "package");
        var zipPath = Path.Combine(versionDirectory, release.AssetName);
        var partPath = zipPath + ".part";
        bool updaterStarted = false;

        try
        {
            TryDeleteDirectory(versionDirectory);
            Directory.CreateDirectory(versionDirectory);

            SetStatus("正在下载更新 0%");
            await DownloadToFileAsync(release.AssetDownloadUrl, partPath);
            File.Move(partPath, zipPath, overwrite: true);

            SetStatus("正在校验升级包...");
            var expectedHash = await DownloadChecksumAsync(release.ChecksumDownloadUrl);
            var actualHash = await ComputeSha256Async(zipPath);
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("升级包 SHA256 校验失败，已删除下载文件。");

            SetStatus("正在解压升级包...");
            Directory.CreateDirectory(packageDirectory);
            try
            {
                ZipFile.ExtractToDirectory(zipPath, packageDirectory, overwriteFiles: true);
            }
            catch (Exception ex)
            {
                throw new UpdateException($"升级包解压失败：{ex.Message}", ex);
            }

            var updaterPath = Path.Combine(packageDirectory, "MotorTester.Updater.exe");
            if (!File.Exists(updaterPath))
                throw new UpdateException("升级包中缺少 MotorTester.Updater.exe。");

            var mainExeName = ResolveMainExeName();
            var logDirectory = Path.Combine(appDirectory, "logs", "update");
            var startInfo = new ProcessStartInfo
            {
                FileName = updaterPath,
                WorkingDirectory = packageDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            startInfo.ArgumentList.Add("--staging");
            startInfo.ArgumentList.Add(packageDirectory);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(appDirectory);
            startInfo.ArgumentList.Add("--exe");
            startInfo.ArgumentList.Add(mainExeName);
            startInfo.ArgumentList.Add("--version");
            startInfo.ArgumentList.Add(release.VersionText);
            startInfo.ArgumentList.Add("--log-dir");
            startInfo.ArgumentList.Add(logDirectory);

            try
            {
                var updaterProcess = Process.Start(startInfo);
                if (updaterProcess is null)
                    throw new UpdateException("无法启动更新器。");
                updaterStarted = true;
                _logger.LogInformation("已启动更新器 PID={Pid}，准备关闭主程序安装 v{Version}",
                    updaterProcess.Id, release.VersionText);
            }
            catch (Exception ex) when (ex is not UpdateException)
            {
                throw new UpdateException($"无法启动更新器：{ex.Message}", ex);
            }

            SetStatus("正在准备重启并安装更新...");
            await Task.Delay(300);
            _dispatcher.Invoke(() => Application.Current.Shutdown());
        }
        catch (Exception ex)
        {
            LogUpdateError("下载/准备更新失败", ex);
            if (!updaterStarted)
            {
                TryDeleteFile(partPath);
                TryDeleteDirectory(versionDirectory);
                SetStatus(string.Empty);
                ShowMessage(owner, BuildErrorMessage(ex, "升级"), "自动更新失败",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private async Task DownloadToFileAsync(string url, string destinationPath)
    {
        using var overallCts = new CancellationTokenSource(DownloadOverallTimeout);
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(overallCts.Token);
        connectCts.CancelAfter(DownloadConnectTimeout);

        HttpResponseMessage response;
        try
        {
            response = await _downloadClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                connectCts.Token);
        }
        catch (OperationCanceledException ex) when (connectCts.IsCancellationRequested && !overallCts.IsCancellationRequested)
        {
            throw new UpdateException("连接 GitHub 下载超时（15 秒），请检查网络或系统代理设置后重试。", ex);
        }
        catch (OperationCanceledException ex) when (overallCts.IsCancellationRequested)
        {
            throw new UpdateException("下载升级包超时（超过 10 分钟），已取消。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"无法连接 GitHub 下载升级包：{ex.Message}", ex);
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            if (statusCode is 403 or 429)
                throw new UpdateException($"下载升级包受限（HTTP {statusCode}，可能触发限流），请稍后重试。");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"下载升级包失败：HTTP {statusCode} {response.ReasonPhrase}。");

            long? contentLength = response.Content.Headers.ContentLength;
            long totalRead = 0;
            int lastPercent = -1;

            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(overallCts.Token);
                await using var destination = new FileStream(
                    destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];

                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(overallCts.Token);
                    readCts.CancelAfter(DownloadStallTimeout);
                    int read;
                    try
                    {
                        read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
                    }
                    catch (OperationCanceledException ex) when (readCts.IsCancellationRequested && !overallCts.IsCancellationRequested)
                    {
                        throw new UpdateException("下载升级包中断（30 秒无数据），已取消。", ex);
                    }
                    catch (OperationCanceledException ex) when (overallCts.IsCancellationRequested)
                    {
                        throw new UpdateException("下载升级包超时（超过 10 分钟），已取消。", ex);
                    }
                    catch (IOException ex)
                    {
                        throw new UpdateException($"下载升级包失败：网络中断（{ex.Message}）。", ex);
                    }

                    if (read == 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, read), overallCts.Token);
                    totalRead += read;
                    if (contentLength is > 0)
                    {
                        int percent = (int)Math.Clamp(totalRead * 100 / contentLength.Value, 0, 100);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            SetStatus($"正在下载更新 {percent}%");
                        }
                    }
                }

                await destination.FlushAsync(overallCts.Token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdateException($"保存升级包失败：{ex.Message}", ex);
            }
        }
    }

    private async Task<string> DownloadChecksumAsync(string url)
    {
        using var cts = new CancellationTokenSource(ApiTimeout);
        try
        {
            using var response = await _downloadClient.GetAsync(
                url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            int statusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"下载 SHA256 校验文件失败：HTTP {statusCode} {response.ReasonPhrase}。");
            var text = await response.Content.ReadAsStringAsync(cts.Token);
            var match = Regex.Match(text, "[0-9a-fA-F]{64}");
            if (!match.Success)
                throw new UpdateException("SHA256 校验文件格式无效。");
            return match.Value;
        }
        catch (OperationCanceledException ex) when (cts.IsCancellationRequested)
        {
            throw new UpdateException("下载 SHA256 校验文件超时，请检查网络或系统代理设置后重试。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"下载 SHA256 校验文件失败：{ex.Message}", ex);
        }
    }

    private static async Task<string> ComputeSha256Async(string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash);
    }

    private static string ResolveMainExeName()
    {
        var processPath = Environment.ProcessPath;
        var fileName = string.IsNullOrWhiteSpace(processPath) ? string.Empty : Path.GetFileName(processPath);
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return "MotorTester.Wpf.exe";
        }
        return fileName;
    }

    private void SetStatus(string text)
    {
        _statusClearCts?.Cancel();
        _statusClearCts?.Dispose();
        _statusClearCts = null;
        _dispatcher.Invoke(() => StatusText = text);
    }

    private void SetTransientStatus(string text, int durationMs)
    {
        var cts = new CancellationTokenSource();
        _statusClearCts?.Cancel();
        _statusClearCts?.Dispose();
        _statusClearCts = cts;
        _dispatcher.Invoke(() => StatusText = text);
        _ = ClearTransientStatusAsync(text, durationMs, cts.Token);
    }

    private async Task ClearTransientStatusAsync(string expectedText, int durationMs, CancellationToken ct)
    {
        try
        {
            await Task.Delay(durationMs, ct);
            _dispatcher.Invoke(() =>
            {
                if (string.Equals(StatusText, expectedText, StringComparison.Ordinal))
                    StatusText = string.Empty;
            });
        }
        catch (OperationCanceledException)
        {
            // 新状态已替换，无需清理
        }
    }

    private MessageBoxResult ShowMessage(
        Window? owner, string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        MessageBoxResult result = MessageBoxResult.None;
        _dispatcher.Invoke(() =>
        {
            var activeOwner = owner is { IsVisible: true } ? owner : null;
            result = activeOwner is null
                ? MessageBox.Show(text, caption, buttons, image)
                : MessageBox.Show(activeOwner, text, caption, buttons, image);
        });
        return result;
    }

    private static string BuildErrorMessage(Exception ex, string action)
    {
        if (ex is UpdateException)
            return ex.Message;

        if (ex is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode is { } statusCode)
            {
                int code = (int)statusCode;
                if (code is 403 or 429)
                    return $"GitHub API 访问受限（HTTP {code}，可能触发限流），请稍后重试。";
                if (code == 404)
                    return "未找到可用 Release（仓库暂无发布版本或资源已删除）。";
                return $"访问 GitHub 失败：HTTP {code} {httpEx.Message}";
            }
            return $"无法连接 GitHub，请检查网络或系统代理设置后重试。\n详细信息：{httpEx.Message}";
        }

        if (ex is TaskCanceledException or TimeoutException)
            return "连接 GitHub 超时，请检查网络或系统代理设置后重试。";
        if (ex is JsonException)
            return "Release 信息格式无效。";
        if (ex is UnauthorizedAccessException)
            return $"文件访问被拒绝：{ex.Message}";
        if (ex is IOException)
            return $"文件操作失败：{ex.Message}";

        return $"{action}失败：{ex.Message}";
    }

    private void LogUpdateError(string message, Exception ex)
    {
        _logger.LogError(ex, "{Message}", message);
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "logs", "update");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"update_{DateTime.Now:yyyyMMdd}.log");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}{ex}{Environment.NewLine}";
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch
        {
            // 日志写入失败忽略
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 清理失败忽略
        }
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

    public void Dispose()
    {
        _statusClearCts?.Cancel();
        _statusClearCts?.Dispose();
        _apiClient.Dispose();
        _downloadClient.Dispose();
    }

    private sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }
}
