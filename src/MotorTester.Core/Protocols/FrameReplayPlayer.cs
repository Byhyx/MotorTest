using System.Globalization;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Protocols;

public class FrameReplayPlayer
{
    private readonly Action<CanFrame> _onFrame;
    private CancellationTokenSource? _cts;
    private List<FrameReplayEntry> _entries = [];
    private int _currentIndex;
    private double _speedMultiplier = 1.0;

    public bool IsPlaying { get; private set; }
    public bool IsPaused { get; private set; }
    public int TotalFrames => _entries.Count;
    public int CurrentIndex => _currentIndex;
    public string? FileName { get; private set; }
    public double SpeedMultiplier
    {
        get => _speedMultiplier;
        set => _speedMultiplier = Math.Clamp(value, 0.1, 100.0);
    }

    public event Action? ProgressChanged;

    public FrameReplayPlayer(Action<CanFrame> onFrame)
    {
        _onFrame = onFrame;
    }

    public bool LoadFromFile(string path)
    {
        Stop();

        try
        {
            var entries = new List<FrameReplayEntry>();
            var lines = File.ReadAllLines(path);
            if (lines.Length < 2) return false;

            DateTime? firstTimestamp = null;

            for (int i = 1; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;

                var parts = line.Split('\t');
                if (parts.Length < 10) continue;

                var timeText = parts[2].Trim();
                if (!DateTime.TryParseExact(timeText, "HH:mm:ss.fff", null,
                        DateTimeStyles.None, out var timestamp))
                    continue;

                var frameIdText = parts[5].Trim();
                if (frameIdText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    frameIdText = frameIdText[2..];
                if (!uint.TryParse(frameIdText, NumberStyles.HexNumber, null,
                        out var frameId))
                    continue;

                var dlcText = parts[8].Trim();
                var dlcHex = dlcText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? dlcText[2..]
                    : dlcText;
                if (!int.TryParse(dlcHex, NumberStyles.HexNumber, null,
                        out var dlc))
                    continue;

                var dataText = parts[9].Trim();
                var dataBytes = ParseHexBytes(dataText, dlc);

                var frame = new CanFrame(frameId, dataBytes);

                if (firstTimestamp == null)
                    firstTimestamp = timestamp;

                var offsetMs = (timestamp - firstTimestamp.Value).TotalMilliseconds;
                entries.Add(new FrameReplayEntry(frame, offsetMs));
            }

            if (entries.Count == 0) return false;

            _entries = entries;
            FileName = Path.GetFileNameWithoutExtension(path);
            _currentIndex = 0;
            ProgressChanged?.Invoke();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Play()
    {
        if (_entries.Count == 0) return;

        if (IsPaused)
        {
            IsPaused = false;
            IsPlaying = true;
            _cts = new CancellationTokenSource();
            _ = RunReplayLoop(_cts.Token, _currentIndex);
            return;
        }

        Stop();
        _currentIndex = 0;
        IsPlaying = true;
        _cts = new CancellationTokenSource();
        _ = RunReplayLoop(_cts.Token, 0);
    }

    public void Pause()
    {
        if (!IsPlaying || IsPaused) return;
        IsPaused = true;
        _cts?.Cancel();
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        IsPlaying = false;
        IsPaused = false;
        _currentIndex = 0;
        ProgressChanged?.Invoke();
    }

    private async Task RunReplayLoop(CancellationToken ct, int startIndex)
    {
        try
        {
            double baseOffsetMs = _entries[startIndex].OffsetMs;
            var sw = System.Diagnostics.Stopwatch.StartNew();

            for (int i = startIndex; i < _entries.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                var entry = _entries[i];
                var targetOffsetMs = (entry.OffsetMs - baseOffsetMs) / _speedMultiplier;
                var elapsed = sw.Elapsed.TotalMilliseconds;
                var delay = Math.Max(1, targetOffsetMs - elapsed);

                try { await Task.Delay((int)delay, ct); }
                catch (OperationCanceledException) { return; }

                ct.ThrowIfCancellationRequested();

                _onFrame(entry.Frame);
                _currentIndex = i + 1;
                ProgressChanged?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsPlaying = false;
                IsPaused = false;
                _currentIndex = _entries.Count;
                ProgressChanged?.Invoke();
            }
        }
    }

    private static byte[] ParseHexBytes(string text, int dlc)
    {
        var result = new byte[Math.Min(8, dlc)];
        var hexParts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < result.Length && i < hexParts.Length; i++)
        {
            if (byte.TryParse(hexParts[i], NumberStyles.HexNumber, null,
                    out var b))
                result[i] = b;
        }
        return result;
    }
}

internal readonly struct FrameReplayEntry
{
    public CanFrame Frame { get; }
    public double OffsetMs { get; }

    public FrameReplayEntry(CanFrame frame, double offsetMs)
    {
        Frame = frame;
        OffsetMs = offsetMs;
    }
}
