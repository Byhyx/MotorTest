# Batch 2 + Batch 3 Performance Optimization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implement the approved Batch 2 + full Batch 3 performance optimizations without changing functional behavior, especially preserving CAN non-8-byte DLC semantics.

**Architecture:** Keep existing module boundaries, replace hot-path implementations only, and preserve public behavior. First land UI/I/O pressure reductions, then router/send-loop allocation/CPU improvements, then SDO snapshot reductions, and finally CanFrame inline payload refactor plus callsite migration.

**Tech Stack:** .NET 9, WPF, CommunityToolkit.Mvvm, Channels, CANopen (CIA301/CIA402), xUnit

---

## File Structure (Planned Changes)

- Modify: `src/MotorTester.Wpf/Views/CanOpenDiagView.xaml.cs`
  - Responsibility: throttle expensive `ScrollIntoView` independently from frame flush cadence.
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
  - Responsibility: move per-frame UI dispatch to buffered sampling + timer-driven UI batch updates.
- Modify: `src/MotorTester.Wpf/WpfDispatcher.cs`
  - Responsibility: reduce synchronous dispatcher blocking and prefer async dispatch behavior for high-frequency use.
- Modify: `src/MotorTester.Wpf/ViewModels/RawFrameMonitorViewModel.cs`
  - Responsibility: replace per-line CSV flush with buffered flush by line/time thresholds.
- Modify: `src/MotorTester.Infrastructure/CanOpen/CanOpenRouter.cs`
  - Responsibility: replace per-dispatch array allocation with subscribe/unsubscribe copy-on-write snapshots.
- Modify: `src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`
  - Responsibility: replace send-loop busy wait with blocking channel read; adapt receive/send to new `CanFrame` data APIs.
- Modify: `src/MotorTester.Infrastructure/CanOpen/SdoTelemetryService.cs`
  - Responsibility: reduce unnecessary byte-array cloning and transient allocations when publishing snapshots.
- Modify: `src/MotorTester.Core/Protocols/CanFrame.cs`
  - Responsibility: implement inline 8-byte payload model + explicit `DataLength` while preserving compatibility.
- Modify callsites for new `CanFrame` API:
  - `src/MotorTester.Wpf/ViewModels/CanOpenDiagViewModel.cs`
  - `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
  - `src/MotorTester.Infrastructure/CanOpen/NmtService.cs`
  - `src/MotorTester.Infrastructure/CanOpen/SdoClient.cs`
  - `src/MotorTester.Infrastructure/CanOpen/MotorController.cs`
  - `src/MotorTester.Core/TestSequence/TestSequenceEngine.cs`
  - `src/MotorTester.Wpf/ViewModels/FirmwareUpdateViewModel.cs`
  - `src/MotorTester.Wpf/Services/CanBaudRateDetectionService.cs`
  - `src/MotorTester.Wpf/ViewModels/BatchSendViewModel.cs`
  - `src/MotorTester.Core/Firmware/FirmwareUpdateService.cs`
- Create: `tests/MotorTester.Core.Tests/Protocols/CanFrameInlineTests.cs`
  - Responsibility: lock CAN length semantics and inline payload behavior.

---

## Execution Order (must match approved spec)

Execute tasks in this order to reduce risk and preserve the validated rollout strategy:

1. Task 2 (UI refresh throttling)
2. Task 3 (CSV batching)
3. Task 4 (router copy-on-write snapshots)
4. Task 5 (send-loop blocking read)
5. Task 6 (SDO snapshot allocation reduction)
6. Task 1 (CanFrame inline model + DLC semantic lock tests)
7. Task 7 (full CanFrame callsite migration + acceptance)

---

### Task 1: Lock CAN length semantics with tests before refactor

**Files:**
- Create: `tests/MotorTester.Core.Tests/Protocols/CanFrameInlineTests.cs`
- Modify: `src/MotorTester.Core/Protocols/CanFrame.cs`
- Test: `tests/MotorTester.Core.Tests/Protocols/CanFrameInlineTests.cs`

- [ ] **Step 1: Write the failing tests for new CanFrame API and DLC semantics**

```csharp
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Protocols;

public class CanFrameInlineTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    public void Constructor_Preserves_DataLength_For_Non8_Frames(int len)
    {
        var src = Enumerable.Range(1, len).Select(i => (byte)i).ToArray();
        var frame = new CanFrame(0x123, src);

        Assert.Equal(len, frame.DataLength);
        for (var i = 0; i < len; i++)
            Assert.Equal(src[i], frame.GetByte(i));
    }

    [Fact]
    public void Constructor_Rejects_Length_Greater_Than_8()
    {
        var src = Enumerable.Range(0, 9).Select(i => (byte)i).ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => new CanFrame(0x123, src));
    }

    [Fact]
    public void ToArray_Returns_Only_Effective_DataLength()
    {
        var frame = new CanFrame(0x200, new byte[] { 0x11, 0x22, 0x33, 0x44 });
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44 }, frame.ToArray());
    }
}
```

- [ ] **Step 2: Run tests to verify they fail on current implementation**

Run: `dotnet test tests/MotorTester.Core.Tests --filter "FullyQualifiedName~CanFrameInlineTests" -v minimal`

Expected: FAIL with missing APIs (e.g., `GetByte`, `ToArray`) or behavior mismatch.

- [ ] **Step 3: Implement inline CanFrame payload model with explicit DataLength**

```csharp
namespace MotorTester.Core.Protocols;

public readonly record struct CanFrame
{
    public uint Id { get; }
    public bool IsExtended { get; }
    public bool IsRemote { get; }
    public int DataLength => _dataLength;

    private readonly byte _dataLength;
    private readonly ulong _payload;

    public CanFrame(uint id, byte[] data, bool isExtended = false, bool isRemote = false)
        : this(id, data.AsSpan(), isExtended, isRemote)
    {
    }

    public CanFrame(uint id, ReadOnlySpan<byte> data, bool isExtended = false, bool isRemote = false)
    {
        if ((uint)data.Length > 8)
            throw new ArgumentOutOfRangeException(nameof(data), "CAN payload length must be 0..8.");

        Id = id;
        IsExtended = isExtended;
        IsRemote = isRemote;
        _dataLength = (byte)data.Length;

        ulong payload = 0;
        for (var i = 0; i < data.Length; i++)
            payload |= (ulong)data[i] << (i * 8);
        _payload = payload;
    }

    public byte GetByte(int index)
    {
        if ((uint)index >= _dataLength)
            throw new ArgumentOutOfRangeException(nameof(index));
        return (byte)((_payload >> (index * 8)) & 0xFF);
    }

    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < _dataLength)
            throw new ArgumentException("Destination too small.", nameof(destination));

        for (var i = 0; i < _dataLength; i++)
            destination[i] = (byte)((_payload >> (i * 8)) & 0xFF);
    }

    public byte[] ToArray()
    {
        var result = new byte[_dataLength];
        CopyTo(result);
        return result;
    }

    public byte[] Data => ToArray(); // compatibility shim for low-frequency callsites
}
```

- [ ] **Step 4: Re-run tests to verify DLC semantics are locked**

Run: `dotnet test tests/MotorTester.Core.Tests --filter "FullyQualifiedName~CanFrameInlineTests" -v minimal`

Expected: PASS.

- [ ] **Step 5: Commit Task 1**

```bash
git add tests/MotorTester.Core.Tests/Protocols/CanFrameInlineTests.cs src/MotorTester.Core/Protocols/CanFrame.cs
git commit -m "test+refactor: lock CAN DLC semantics with inline CanFrame payload"
```

---

### Task 2: UI refresh throttling for raw frame view, trend chart, and dispatcher

**Files:**
- Modify: `src/MotorTester.Wpf/Views/CanOpenDiagView.xaml.cs`
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
- Modify: `src/MotorTester.Wpf/WpfDispatcher.cs`
- Test: Manual UI verification in running app

- [ ] **Step 1: Throttle DataGrid auto-scroll independently from 50ms flush**

```csharp
private static readonly TimeSpan ScrollInterval = TimeSpan.FromMilliseconds(180);
private DateTime _lastScrollAtUtc = DateTime.MinValue;

_refreshTimer.Tick += (_, _) =>
{
    if (DataContext is MainViewModel { RawFrameMonitor: var vm })
    {
        vm.Flush();
        if (!vm.AutoScroll || vm.Frames.Count == 0) return;

        var now = DateTime.UtcNow;
        if (now - _lastScrollAtUtc < ScrollInterval) return;
        _lastScrollAtUtc = now;
        RawFrameDataGrid.ScrollIntoView(vm.Frames[^1]);
    }
};
```

- [ ] **Step 2: Replace per-frame dispatcher invoke in trend chart with buffered batch flush**

```csharp
private readonly Queue<(int Channel, double Value)> _pendingPoints = new();
private readonly object _pendingLock = new();
private readonly DispatcherTimer _plotRefreshTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

public FrameTrendViewModel(ICanBus canBus)
{
    _canBus = canBus;
    _plotRefreshTimer.Tick += (_, _) => FlushPendingPoints();
    // existing initialization...
}

private void OnFrameReceived(CanFrame frame)
{
    if (!IsRunning) return;
    var now = DateTime.Now;

    for (int ch = 0; ch < 4; ch++)
    {
        if (!_configs[ch].Enabled || frame.Id != _configs[ch].CobId) continue;
        if ((now - _lastSampleTimes[ch]).TotalMilliseconds < SampleIntervalMs) continue;
        _lastSampleTimes[ch] = now;

        int len = _configs[ch].EndByte - _configs[ch].StartByte + 1;
        if (len < 1 || len > 8 || frame.DataLength < _configs[ch].EndByte + 1) continue;

        var value = DecodeEngineeringValue(frame, _configs[ch], len);
        lock (_pendingLock)
            _pendingPoints.Enqueue((ch, value));
    }
}

private void FlushPendingPoints()
{
    List<(int Channel, double Value)> batch;
    lock (_pendingLock)
    {
        if (_pendingPoints.Count == 0) return;
        batch = new List<(int Channel, double Value)>(_pendingPoints.Count);
        while (_pendingPoints.Count > 0)
            batch.Add(_pendingPoints.Dequeue());
    }

    foreach (var (channel, value) in batch)
    {
        _series[channel].Points.Add(new DataPoint(_sampleCount, value));
        if (_series[channel].Points.Count > 500) _series[channel].Points.RemoveAt(0);
        _sampleCount++;
    }

    if (AutoScroll && PlotModel.Axes[0] is LinearAxis xAxis)
    {
        xAxis.Minimum = Math.Max(0, _sampleCount - 500);
        xAxis.Maximum = _sampleCount;
    }

    PlotModel.InvalidatePlot(true);
}
```

- [ ] **Step 3: Start/stop trend flush timer together with monitor state**

```csharp
[RelayCommand]
private void Start()
{
    _canBus.FrameReceived -= OnFrameReceived;
    try
    {
        var inputs = new[]
        {
            (Enable1, CobId1, StartByte1, EndByte1, UseRightAxis1, IsSigned1, Scale1, Offset1),
            (Enable2, CobId2, StartByte2, EndByte2, UseRightAxis2, IsSigned2, Scale2, Offset2),
            (Enable3, CobId3, StartByte3, EndByte3, UseRightAxis3, IsSigned3, Scale3, Offset3),
            (Enable4, CobId4, StartByte4, EndByte4, UseRightAxis4, IsSigned4, Scale4, Offset4)
        };

        for (int i = 0; i < 4; i++)
        {
            if (!inputs[i].Item1 || string.IsNullOrWhiteSpace(inputs[i].Item2))
            {
                _configs[i].Enabled = false;
                continue;
            }

            var cobText = inputs[i].Item2.Trim();
            if (cobText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) cobText = cobText[2..];
            if (!uint.TryParse(cobText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cobId))
            {
                StatusText = $"通道{i + 1} COB-ID 格式错误";
                return;
            }

            if (!int.TryParse(inputs[i].Item3.Trim(), out var startByte) || !int.TryParse(inputs[i].Item4.Trim(), out var endByte))
            {
                StatusText = $"通道{i + 1} 字节范围格式错误";
                return;
            }

            if (!TryParseDouble(inputs[i].Item7, out var scale))
            {
                StatusText = $"通道{i + 1} Scale 格式错误";
                return;
            }

            if (!TryParseDouble(inputs[i].Item8, out var offset))
            {
                StatusText = $"通道{i + 1} Offset 格式错误";
                return;
            }

            _configs[i].CobId = cobId;
            _configs[i].StartByte = startByte;
            _configs[i].EndByte = endByte;
            if (_configs[i].StartByte < 0 || _configs[i].EndByte > 7 || _configs[i].StartByte > _configs[i].EndByte)
            {
                StatusText = $"通道{i + 1}字节范围错误";
                return;
            }

            _configs[i].UseRightAxis = inputs[i].Item5;
            _configs[i].IsSigned = inputs[i].Item6;
            _configs[i].Scale = scale;
            _configs[i].Offset = offset;
            _configs[i].Enabled = true;
            _series[i].YAxisKey = _configs[i].UseRightAxis ? RightAxisKey : LeftAxisKey;
            _series[i].Title = _configs[i].UseRightAxis ? $"通道{i + 1}(右轴)" : $"通道{i + 1}(左轴)";
        }

        for (int i = 0; i < 4; i++) _lastSampleTimes[i] = DateTime.MinValue;
        ((LinearAxis)PlotModel.Axes[1]).Reset();
        ((LinearAxis)PlotModel.Axes[2]).Reset();
        PlotModel.InvalidatePlot(true);

        _canBus.FrameReceived += OnFrameReceived;
        _plotRefreshTimer.Start();
        IsRunning = true;
        StatusText = "监控中";
    }
    catch
    {
        StatusText = "参数格式错误";
    }
}

[RelayCommand]
private void Stop()
{
    _canBus.FrameReceived -= OnFrameReceived;
    _plotRefreshTimer.Stop();
    IsRunning = false;
    StatusText = "已停止";
}

public void Dispose()
{
    _plotRefreshTimer.Stop();
    if (IsRunning) _canBus.FrameReceived -= OnFrameReceived;
}
```

- [ ] **Step 4: Make WpfDispatcher avoid unnecessary synchronous blocking**

```csharp
public class WpfDispatcher : IUiDispatcher
{
    public void Invoke(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }

    public Task InvokeAsync(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return Task.CompletedTask;

        if (dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action, DispatcherPriority.Background).Task;
    }
}
```

- [ ] **Step 5: Run manual UI verification scenario**

Run:
1. `dotnet run --project src/MotorTester.Wpf`
2. Open CANOpen diagnosis page and start raw frame capture.
3. Confirm frame list updates smoothly while auto-scroll updates ~5 times/sec.
4. Open trend window and confirm line updates remain responsive under sustained frame input.

Expected: no functional behavior changes; lower visible UI stutter.

- [ ] **Step 6: Commit Task 2**

```bash
git add src/MotorTester.Wpf/Views/CanOpenDiagView.xaml.cs src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs src/MotorTester.Wpf/WpfDispatcher.cs
git commit -m "perf: throttle CAN diagnostics UI refresh and reduce dispatcher blocking"
```

---

### Task 3: CSV raw frame write batching (line + time thresholds)

**Files:**
- Modify: `src/MotorTester.Wpf/ViewModels/RawFrameMonitorViewModel.cs`
- Test: Manual save-to-file stress scenario

- [ ] **Step 1: Add CSV buffering fields and flush thresholds**

```csharp
private const int CsvFlushLineThreshold = 200;
private static readonly TimeSpan CsvFlushInterval = TimeSpan.FromMilliseconds(500);

private readonly object _csvLock = new();
private readonly List<string> _csvPendingLines = new(CsvFlushLineThreshold);
private DateTime _lastCsvFlushUtc = DateTime.UtcNow;
```

- [ ] **Step 2: Buffer CSV writes instead of flushing every frame**

```csharp
private void WriteToCsv(FrameItem item)
{
    try
    {
        lock (_csvLock)
        {
            if (_csvWriter is null) return;

            _csvPendingLines.Add($"{item.TimestampStr},{item.Direction},{item.IdStr},{item.DataStr}");
            TryFlushCsvBufferNoThrow(force: false);
        }
    }
    catch { }
}
```

- [ ] **Step 3: Implement threshold/time-based flush and forced flush on stop/close**

```csharp
private void TryFlushCsvBufferNoThrow(bool force)
{
    if (_csvWriter is null || _csvPendingLines.Count == 0)
        return;

    var now = DateTime.UtcNow;
    var shouldFlush = force
        || _csvPendingLines.Count >= CsvFlushLineThreshold
        || (now - _lastCsvFlushUtc) >= CsvFlushInterval;

    if (!shouldFlush) return;

    foreach (var line in _csvPendingLines)
        _csvWriter.WriteLine(line);

    _csvPendingLines.Clear();
    _csvWriter.Flush();
    _lastCsvFlushUtc = now;
}

private void CloseCsvWriter()
{
    lock (_csvLock)
    {
        TryFlushCsvBufferNoThrow(force: true);
        _csvWriter?.Dispose();
        _csvWriter = null;
    }
}
```

- [ ] **Step 4: Trigger periodic time-based flush during UI Flush cycle**

```csharp
public void Flush()
{
    List<FrameItem> batch;
    lock (_pendingLock)
    {
        if (_pendingFrames.Count == 0) goto UpdateStats;
        batch = new List<FrameItem>(_pendingFrames);
        _pendingFrames.Clear();
    }

    foreach (var item in batch)
    {
        if (Frames.Count >= MaxDisplayCount)
            Frames.RemoveAt(0);
        Frames.Add(item);
    }

UpdateStats:
    var stats = _canBus.GetStats();
    RxCount = stats.RxCount;
    TxCount = stats.TxCount;
    TxErrorCount = stats.TxErrorCount;
    RxDrop = stats.RxDropCount;

    var now = DateTime.Now;
    var elapsed = (now - _lastCalcTime).TotalSeconds;
    if (elapsed >= 1.0)
    {
        long totalFrames = (stats.RxCount - _lastRxCount) + (stats.TxCount - _lastTxCount);
        long totalBits = totalFrames * 130;
        int baudRate = _settings.Current.Connection.BaudRate switch
        {
            "Baud125K" => 125000,
            "Baud250K" => 250000,
            "Baud500K" => 500000,
            "Baud1000K" => 1000000,
            _ => 500000
        };

        BusLoad = (totalBits / elapsed / baudRate) * 100.0;
        _lastRxCount = stats.RxCount;
        _lastTxCount = stats.TxCount;
        _lastCalcTime = now;
    }

    lock (_csvLock)
        TryFlushCsvBufferNoThrow(force: false);
}
```

- [ ] **Step 5: Run manual CSV stress verification**

Run:
1. `dotnet run --project src/MotorTester.Wpf`
2. Enable capture and save-to-file.
3. Feed high frame rate traffic for 5+ minutes.
4. Stop capture, then close app.
5. Inspect CSV tail for complete lines and expected recent timestamps.

Expected: reduced UI stalls during save; file remains complete on stop/exit.

- [ ] **Step 6: Commit Task 3**

```bash
git add src/MotorTester.Wpf/ViewModels/RawFrameMonitorViewModel.cs
git commit -m "perf: batch raw frame CSV writes with threshold-based flushing"
```

---

### Task 4: Remove per-frame router snapshot allocation

**Files:**
- Modify: `src/MotorTester.Infrastructure/CanOpen/CanOpenRouter.cs`
- Test: `dotnet build` + behavior smoke via existing CANOpen flows

- [ ] **Step 1: Add copy-on-write snapshot field**

```csharp
private readonly List<Subscription> _subscriptions = [];
private readonly Lock _lock = new();
private Subscription[] _snapshot = [];
```

- [ ] **Step 2: Rebuild snapshot only on subscribe/unsubscribe**

```csharp
public IDisposable Subscribe(Func<CanFrame, bool> predicate, Action<CanFrame> handler)
{
    var sub = new Subscription(predicate, handler, this);
    lock (_lock)
    {
        _subscriptions.Add(sub);
        _snapshot = [.. _subscriptions];
    }
    return sub;
}

private void Remove(Subscription sub)
{
    lock (_lock)
    {
        _subscriptions.Remove(sub);
        _snapshot = [.. _subscriptions];
    }
}
```

- [ ] **Step 3: Dispatch directly over current snapshot (no per-frame array alloc)**

```csharp
private void Dispatch(CanFrame frame)
{
    var current = _snapshot;
    foreach (var sub in current)
        if (sub.Predicate(frame))
            sub.Handler(frame);
}
```

- [ ] **Step 4: Build and smoke check CANOpen route behavior**

Run:
- `dotnet build`
- `dotnet run --project src/MotorTester.Wpf`

Expected: NMT/SDO/PDO flows behave exactly as before; no missing callbacks.

- [ ] **Step 5: Commit Task 4**

```bash
git add src/MotorTester.Infrastructure/CanOpen/CanOpenRouter.cs
git commit -m "perf: use copy-on-write snapshots in CANopen router dispatch"
```

---

### Task 5: Convert Zlg send loop from busy wait to blocking read

**Files:**
- Modify: `src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`
- Test: Build + runtime smoke

- [ ] **Step 1: Convert send loop to async blocking read pipeline**

```csharp
_sendTask = Task.Run(() => SendLoopAsync(token), token);

private unsafe async Task SendLoopAsync(CancellationToken ct)
{
    try
    {
        while (await _txChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (_txChannel.Reader.TryRead(out var frame))
            {
                var obj = new VCI_CAN_OBJ
                {
                    ID = frame.Id,
                    DataLen = (byte)Math.Min(frame.DataLength, 8),
                    ExternFlag = (byte)(frame.IsExtended ? 1 : 0),
                    RemoteFlag = (byte)(frame.IsRemote ? 1 : 0),
                    SendType = 0,
                    TimeFlag = 0
                };

                for (var i = 0; i < obj.DataLen; i++)
                    obj.Data[i] = frame.GetByte(i);

                var result = ZlgNative.VCI_Transmit(DeviceType, _devIndex, _channel, &obj, 1);
                if (result == 1)
                {
                    Interlocked.Increment(ref _txCount);
                    FrameSent?.Invoke(frame);
                }
                else
                {
                    Interlocked.Increment(ref _txErrorCount);
                    _logger.LogError("发送CAN帧失败 FrameId=0x{FrameId:X}", frame.Id);
                    StatusChanged?.Invoke(CanBusStatus.Error);
                }
            }
        }
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
    }
}
```

- [ ] **Step 2: Keep receive loop behavior but align to new frame constructor usage**

```csharp
int len = Math.Min(obj.DataLen, (byte)8);
Span<byte> tmp = stackalloc byte[len];
for (int j = 0; j < len; j++)
    tmp[j] = obj.Data[j];

var frame = new CanFrame(obj.ID, tmp, obj.ExternFlag != 0, obj.RemoteFlag != 0);
```

- [ ] **Step 3: Run build and startup smoke check**

Run:
- `dotnet build`
- `dotnet run --project src/MotorTester.Wpf`

Expected: CAN open/send/receive still works; no CPU spin from send thread at idle.

- [ ] **Step 4: Commit Task 5**

```bash
git add src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs
git commit -m "perf: replace ZLG send-loop busy wait with blocking channel reads"
```

---

### Task 6: Reduce SDO telemetry snapshot allocation churn

**Files:**
- Modify: `src/MotorTester.Infrastructure/CanOpen/SdoTelemetryService.cs`
- Test: Build + telemetry runtime behavior check

- [ ] **Step 1: Store field bytes only when content changes**

```csharp
private static bool SequenceEqual(byte[]? left, byte[] right)
{
    if (left is null || left.Length != right.Length) return false;
    for (var i = 0; i < right.Length; i++)
        if (left[i] != right[i]) return false;
    return true;
}

// in PollAddressGroupAsync lock section:
if (!SequenceEqual(field.Data, result.Data))
{
    field.Data = (byte[])result.Data.Clone();
    field.SnapshotBytes = null;
}
field.SampledAtUtc = DateTime.UtcNow;
field.HasValue = true;
```

- [ ] **Step 2: Cache immutable snapshot byte[] per field to avoid repeat cloning**

```csharp
private sealed class FieldState
{
    public byte[]? Data { get; set; }
    public byte[]? SnapshotBytes { get; set; }
    public DateTime SampledAtUtc { get; set; }
    public bool HasValue { get; set; }
}

// in PublishSnapshot field projection:
if (field.HasValue && field.Data is not null)
    field.SnapshotBytes ??= (byte[])field.Data.Clone();

fields[pair.Key] = new SdoFieldSnapshot(
    pair.Key,
    field.SnapshotBytes ?? [],
    field.SampledAtUtc,
    quality);
```

- [ ] **Step 3: Keep ISdoSnapshotStore external semantics unchanged**

```csharp
snapshot = new NodeSdoSnapshot
{
    NodeId = nodeId,
    UpdatedAtUtc = nowUtc,
    MotorData = state.LastData with { Timestamp = DateTime.Now },
    Fields = fields
};

_latestSnapshots[nodeId] = snapshot;
SnapshotUpdated?.Invoke(snapshot);
```

- [ ] **Step 4: Build and runtime check telemetry updates**

Run:
- `dotnet build`
- `dotnet run --project src/MotorTester.Wpf`

Expected: telemetry still updates, no functional regressions in displayed motor realtime data.

- [ ] **Step 5: Commit Task 6**

```bash
git add src/MotorTester.Infrastructure/CanOpen/SdoTelemetryService.cs
git commit -m "perf: reduce SDO telemetry clone churn in polling and snapshot publish"
```

---

### Task 7: Migrate high-frequency CanFrame callsites and run full acceptance

**Files:**
- Modify:
  - `src/MotorTester.Wpf/ViewModels/CanOpenDiagViewModel.cs`
  - `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
  - `src/MotorTester.Infrastructure/CanOpen/NmtService.cs`
  - `src/MotorTester.Infrastructure/CanOpen/SdoClient.cs`
  - `src/MotorTester.Infrastructure/CanOpen/MotorController.cs`
  - `src/MotorTester.Core/TestSequence/TestSequenceEngine.cs`
  - `src/MotorTester.Wpf/ViewModels/FirmwareUpdateViewModel.cs`
  - `src/MotorTester.Wpf/Services/CanBaudRateDetectionService.cs`
  - `src/MotorTester.Wpf/ViewModels/BatchSendViewModel.cs`
  - `src/MotorTester.Core/Firmware/FirmwareUpdateService.cs`
- Test:
  - `tests/MotorTester.Core.Tests/Protocols/CanFrameInlineTests.cs`
  - full build and manual acceptance checklist

- [ ] **Step 1: Replace `.Data.Length` checks with `DataLength` across these exact files**

```csharp
// before
if (frame.Data.Length >= 5)

// after
if (frame.DataLength >= 5)
```

- [ ] **Step 2: Replace `frame.Data[index]` reads with `frame.GetByte(index)` across these exact files**

```csharp
// before
if (frame.Data[0] == 0x40 && frame.Data[1] == 0x00)

// after
if (frame.GetByte(0) == 0x40 && frame.GetByte(1) == 0x00)
```

- [ ] **Step 3: Keep low-frequency compatibility paths explicit in logging/export paths**

```csharp
// before
_logger.LogDebug("Frame={Data}", BitConverter.ToString(frame.Data));

// after
_logger.LogDebug("Frame={Data}", BitConverter.ToString(frame.ToArray()));
```

- [ ] **Step 4: Run automated tests and full build**

Run:
- `dotnet test tests/MotorTester.Core.Tests`
- `dotnet build`

Expected: PASS, no compile errors in migrated callsites.

- [ ] **Step 5: Run manual acceptance checklist from approved spec**

Run:
1. `dotnet run --project src/MotorTester.Wpf`
2. Verify non-8-byte CAN send cases: 2/4/6/8 bytes keep DLC/content consistent.
3. Verify PDO variable-length receive parsing works.
4. Verify core flows: connection, node discovery, SDO read/write, jog/start/stop, version read.
5. Run 10-minute high frame rate comparison and capture:
   - allocation/GC trend (Visual Studio diagnostic tools or dotnet-counters)
   - CPU trend at idle/mid load
   - UI smoothness (raw frame + trend chart)
   - CSV save throughput without obvious stutter

Expected: no functional change, observable perf improvements.

- [ ] **Step 6: Commit Task 7**

```bash
git add src/MotorTester.Wpf/ViewModels/CanOpenDiagViewModel.cs src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs src/MotorTester.Infrastructure/CanOpen/NmtService.cs src/MotorTester.Infrastructure/CanOpen/SdoClient.cs src/MotorTester.Infrastructure/CanOpen/MotorController.cs src/MotorTester.Core/TestSequence/TestSequenceEngine.cs src/MotorTester.Wpf/ViewModels/FirmwareUpdateViewModel.cs src/MotorTester.Wpf/Services/CanBaudRateDetectionService.cs src/MotorTester.Wpf/ViewModels/BatchSendViewModel.cs src/MotorTester.Core/Firmware/FirmwareUpdateService.cs
git commit -m "perf: migrate high-frequency frame access to inline CanFrame API"
```

---

## Final Validation Gate (Before Merge)

- [ ] `dotnet test tests/MotorTester.Core.Tests`
- [ ] `dotnet build`
- [ ] Manual regression checklist passed (spec section 6.1)
- [ ] Performance acceptance checklist passed (spec section 6.2)
- [ ] Stability run 2~4 hours passed (spec section 6.3)
- [ ] No new high-priority defects

---

## Notes on Scope Discipline

- This plan intentionally excludes security Batch 1 hardening items (DLL load/signature/path whitelist).
- This plan does not change business flow, UI workflow, or CANopen protocol semantics.
- Any discovered issue outside batch-2/3 scope should be logged separately, not folded into these commits.
