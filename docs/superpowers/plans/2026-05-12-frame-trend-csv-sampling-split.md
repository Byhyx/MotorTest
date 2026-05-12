# Frame Trend CSV Sampling Split Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a UI option so FrameTrend CSV export can save all decoded matching frames independently from chart sampling, while preserving the current sampled-chart behavior.

**Architecture:** Split the current single path into a CSV session-capture path and a chart-display path inside `FrameTrendViewModel`. When `SaveAllDecodedFramesToCsv` is enabled, every enabled-channel COB-ID match with a valid byte range is decoded and appended to `_sessionSamples`; only the chart path remains gated by `SampleIntervalMs`. When disabled, CSV capture keeps the current behavior by recording only points accepted for chart display.

**Tech Stack:** WPF, CommunityToolkit.Mvvm source-generated observable properties/commands, OxyPlot, .NET 9.

---

## File Map

- Modify `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
  - Add `SaveAllDecodedFramesToCsv` observable property.
  - Add independent CSV sample index counter.
  - Move session sample append out of `FlushPendingPoints()` and into a focused helper.
  - Update `OnFrameReceived()` so CSV capture can occur before `SampleIntervalMs` filtering.
- Modify `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml`
  - Add a checkbox next to existing chart settings.
- Verify with builds and a small harness/procedure that same-ID replay rows can all be exported when the option is enabled.

No new production files are required.

---

### Task 1: Add CSV capture mode state

**Files:**
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs:70-110`

- [ ] **Step 1: Add observable property for the UI option**

In `FrameTrendViewModel.cs`, add this property near the existing chart settings properties, after `MaxPoints`:

```csharp
[ObservableProperty] private bool _saveAllDecodedFramesToCsv = true;
```

The generated binding property will be named `SaveAllDecodedFramesToCsv`.

- [ ] **Step 2: Add a separate CSV sample index field**

In the same file, add this field next to `_sampleCount`:

```csharp
private long _csvSampleCount;
```

This keeps CSV row numbering independent from chart sample numbering when CSV captures more points than the chart.

- [ ] **Step 3: Reset CSV sample index on clear**

In `Clear()`, immediately after `_sampleCount = 0;`, add:

```csharp
_csvSampleCount = 0;
```

Expected resulting section:

```csharp
foreach (var s in _series) s.Points.Clear();
_sampleCount = 0;
_csvSampleCount = 0;
for (int i = 0; i < 4; i++) UpdateIncrementalStatsClear(i);
```

- [ ] **Step 4: Build to verify generated property compiles**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds. Existing obsolete warning for `Axis.AxisChanged` is acceptable.

---

### Task 2: Split CSV session capture from chart pending points

**Files:**
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs:606-677`

- [ ] **Step 1: Add a session sample append helper**

Add this method before `OnFrameReceived(CanFrame frame)`:

```csharp
private void AppendSessionSample(PendingPoint point)
{
    lock (_sessionSamplesLock)
    {
        _sessionSamples.Add(new TrendSample(
            _csvSampleCount++,
            point.Timestamp,
            point.ChannelIndex,
            point.Value,
            point.CobId,
            point.StartByte,
            point.EndByte,
            point.IsSigned,
            point.UseRightAxis,
            point.Scale,
            point.Offset));
    }
}
```

- [ ] **Step 2: Replace `OnFrameReceived` with split capture logic**

Replace the current `OnFrameReceived(CanFrame frame)` method with this full version:

```csharp
private void OnFrameReceived(CanFrame frame)
{
    if (!IsRunning) return;
    var now = DateTime.Now;

    for (int ch = 0; ch < 4; ch++)
    {
        var config = _configs[ch];
        if (!config.Enabled || frame.Id != config.CobId) continue;

        int len = config.EndByte - config.StartByte + 1;
        if (len < 1 || len > 8 || frame.DataLength < config.EndByte + 1) continue;

        var value = DecodeEngineeringValue(frame, config, len);
        var point = new PendingPoint(
            ch,
            value,
            now,
            config.CobId,
            config.StartByte,
            config.EndByte,
            config.IsSigned,
            config.UseRightAxis,
            config.Scale,
            config.Offset);

        if (SaveAllDecodedFramesToCsv)
            AppendSessionSample(point);

        if ((now - _lastSampleTimes[ch]).TotalMilliseconds < SampleIntervalMs) continue;
        _lastSampleTimes[ch] = now;

        if (!SaveAllDecodedFramesToCsv)
            AppendSessionSample(point);

        lock (_pendingPointsLock)
        {
            _pendingPoints.Enqueue(point);
        }
    }
}
```

This preserves current chart behavior while allowing CSV capture to happen before chart sampling.

- [ ] **Step 3: Remove session append from `FlushPendingPoints()`**

In `FlushPendingPoints()`, delete the `newSessionSamples` list creation, the `newSessionSamples.Add(...)` block inside the loop, and the lock block that appends `newSessionSamples` to `_sessionSamples`.

The resulting loop must be:

```csharp
int maxSample = _sampleCount;
foreach (var point in _flushBatch)
{
    chPoints[point.ChannelIndex].Add(new DataPoint(maxSample, point.Value));
    maxSample++;
}
_sampleCount = maxSample;
```

Do not change the chart trimming logic below it.

- [ ] **Step 4: Build to verify the split compiles**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds. Existing obsolete warning for `Axis.AxisChanged` is acceptable.

---

### Task 3: Add UI checkbox for CSV capture mode

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml:70-77`

- [ ] **Step 1: Add checkbox after max points input**

In `FrameTrendWindow.xaml`, insert this checkbox after the `MaxPoints` TextBox and before `抗尖峰自适应(P1~P99)`:

```xml
<CheckBox Content="CSV保存全部解码帧"
          IsChecked="{Binding SaveAllDecodedFramesToCsv}"
          ToolTip="开启后，CSV保存所有匹配通道且字节范围合法的解码帧；关闭后仅保存曲线采样点。"
          VerticalAlignment="Center" Margin="0,0,10,0"/>
```

Keep existing input heights unchanged; do not add fixed `Height`.

- [ ] **Step 2: Build to verify XAML binding compiles**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds. Existing obsolete warning for `Axis.AxisChanged` is acceptable.

---

### Task 4: Verify behavior and regression safety

**Files:**
- No production code changes expected.

- [ ] **Step 1: Run WPF build**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds.

- [ ] **Step 2: Run full solution build**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/MotorTester.slnx"
```

Expected: build succeeds.

- [ ] **Step 3: Run core tests**

Run:

```bash
dotnet test "D:/C#prj/MotorTester/tests/MotorTester.Core.Tests/MotorTester.Core.Tests.csproj"
```

Expected: all 37 existing tests pass.

- [ ] **Step 4: Manual replay verification**

Use the user's replay file that contains 1753 rows for the selected frame ID.

1. Open “帧数据曲线监控”.
2. Configure the channel COB-ID to the tested frame ID.
3. Keep `采样间隔` at the same value that previously produced 1124 CSV rows.
4. Ensure `CSV保存全部解码帧` is checked.
5. Click `清空`.
6. Replay the file to completion.
7. Click `保存解码CSV`.
8. Count CSV data rows excluding the header.

Expected: CSV data row count equals the number of replay rows for enabled matching COB-ID and valid byte range. For the reported case, expected count is 1753 if all 1753 source rows parse successfully and have enough DLC for the configured byte range.

- [ ] **Step 5: Manual sampled mode verification**

1. Click `清空`.
2. Uncheck `CSV保存全部解码帧`.
3. Replay the same file to completion with the same `采样间隔`.
4. Export CSV.

Expected: CSV data row count is reduced by sampling, matching the prior behavior near 1124 for the reported file.

---

## Self-Review

Spec coverage:
- Adds UI option: Task 3.
- Saves all matching decoded frames when enabled: Task 2.
- Keeps chart sampled by `SampleIntervalMs`: Task 2 keeps sampling before `_pendingPoints.Enqueue`.
- Preserves current behavior when disabled: Task 2 appends session samples only after the sampling gate when disabled.
- Verification covers build, tests, and replay/manual row-count checks: Task 4.

Placeholder scan:
- No TBD/TODO/fill-in placeholders.
- Exact files, code blocks, and commands are included.

Type consistency:
- `SaveAllDecodedFramesToCsv` is generated from `_saveAllDecodedFramesToCsv` and used by XAML binding.
- `AppendSessionSample(PendingPoint point)` uses the existing `PendingPoint` and `TrendSample` fields.
- `_csvSampleCount` is `long`, matching `TrendSample.SampleIndex`.
