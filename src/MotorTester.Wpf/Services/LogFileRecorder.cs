using System.IO;
using System.Text;

namespace MotorTester.Wpf.Services;

/// <summary>
/// 将日志文本的增量行后台写入程序目录 logs/ 下的文本文件。
/// 文件名：{类型}[_0x节点]_{yyyyMMdd_HHmmss}.txt；
/// 单文件超过 10MB 自动分卷为下一个带序号的文件（_001、_002…）。
/// </summary>
public sealed class LogFileRecorder : IDisposable
{
    private const long MaxFileBytes = 10L * 1024 * 1024;

    private readonly string _logDir;
    private readonly string _baseName;
    private StreamWriter? _writer;
    private int _volume;
    private string _previousText = string.Empty;

    public string? CurrentFilePath { get; private set; }

    public event Action<string>? FileChanged;

    public LogFileRecorder(string logType, byte? nodeId, DateTime startedAt)
    {
        _logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        var nodePart = nodeId.HasValue ? $"_0x{nodeId.Value:X2}" : string.Empty;
        _baseName = $"{logType}{nodePart}_{startedAt:yyyyMMdd_HHmmss}";
    }

    /// <summary>设置起始日志文本作为基线（不写入已有内容，只记录之后新增的行）。</summary>
    public void SetBaseline(string? text) => _previousText = text ?? string.Empty;

    public string Start()
    {
        Directory.CreateDirectory(_logDir);
        OpenNextVolume();
        return CurrentFilePath!;
    }

    public void WriteDelta(string? newText)
    {
        if (_writer is null)
            return;

        var current = newText ?? string.Empty;
        var added = ExtractAppendedLines(_previousText, current);
        _previousText = current;
        if (added.Count == 0)
            return;

        foreach (var line in added)
        {
            if (_writer is null)
                return;

            long lineBytes = Encoding.UTF8.GetByteCount(line) + Encoding.UTF8.GetByteCount(Environment.NewLine);
            if (_writer.BaseStream.Length > 0 && _writer.BaseStream.Length + lineBytes > MaxFileBytes)
                OpenNextVolume();

            _writer?.WriteLine(line);
        }
    }

    private void OpenNextVolume()
    {
        _writer?.Dispose();

        Directory.CreateDirectory(_logDir);
        string path;
        do
        {
            var suffix = _volume == 0 ? string.Empty : $"_{_volume:D3}";
            path = Path.Combine(_logDir, $"{_baseName}{suffix}.txt");
            _volume++;
        } while (File.Exists(path));

        _writer = new StreamWriter(path, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        CurrentFilePath = path;
        FileChanged?.Invoke(path);
    }

    private static List<string> ExtractAppendedLines(string previous, string current)
    {
        var newLines = SplitLines(current);
        if (newLines.Count == 0)
            return [];

        var prevLines = SplitLines(previous);
        if (prevLines.Count == 0)
            return newLines;

        // 日志可能因环形截断丢掉头部，故用“旧日志后缀 == 新日志前缀”求重叠
        int maxOverlap = Math.Min(prevLines.Count, newLines.Count);
        for (int k = maxOverlap; k >= 1; k--)
        {
            bool match = true;
            int prevStart = prevLines.Count - k;
            for (int i = 0; i < k; i++)
            {
                if (prevLines[prevStart + i] != newLines[i])
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return newLines.GetRange(k, newLines.Count - k);
        }

        return newLines;
    }

    private static List<string> SplitLines(string text)
        => text.Split('\n')
               .Select(l => l.TrimEnd('\r'))
               .Where(l => l.Length > 0)
               .ToList();

    public void Dispose()
    {
        _writer?.Dispose();
        _writer = null;
    }
}
