# Frame Trend Replay Start Stop Merge Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Remove separate replay play/stop controls and make FrameTrend Start/Stop control both live charting and file replay, with a new Close File action to unload replay data.

**Architecture:** Keep all behavior inside the existing `FrameTrendViewModel`; the view only changes button layout/bindings. `Start()` remains the single entry point for starting curve monitoring, and if a replay file is loaded it starts replay after the chart subscription/timer are active. `Stop()` remains the single stop path and stops replay when active.

**Tech Stack:** WPF, CommunityToolkit.Mvvm source-generated commands/properties, existing `FrameReplayPlayer`, .NET 9.

---

## File Map

- Modify `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
  - Remove dependency on separate replay play/stop commands from the UI path.
  - Add a new `CloseReplayFile` command.
  - Make `Start()` start replay automatically when a file is loaded.
  - Make `Stop()` stop replay automatically when replay is active or loaded.
- Modify `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml`
  - Remove replay play/pause and replay stop buttons.
  - Add `关闭文件` button next to `加载文件`.
  - Keep replay filename/progress status text.

No remote push should be performed for this task.

---

### Task 1: Update replay command behavior in the ViewModel

**Files:**
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs:196-361`

- [ ] **Step 1: Add a helper to reset replay UI state**

In `FrameTrendViewModel.cs`, add this method after `LoadReplayFile()`:

```csharp
private void ResetReplayState(string statusText)
{
    IsReplayPlaying = false;
    IsReplayPaused = false;
    ReplayPlayButtonText = "▶ 播放";
    ReplayCurrentFrame = 0;
    ReplayStatusText = statusText;
}
```

This keeps existing properties consistent even though play/stop buttons are removed from the UI.

- [ ] **Step 2: Add CloseReplayFile command**

Add this command after `ResetReplayState(...)`:

```csharp
[RelayCommand]
private void CloseReplayFile()
{
    _replayPlayer.Stop();
    HasReplayData = false;
    ReplayFileName = string.Empty;
    ReplayTotalFrames = 0;
    ResetReplayState("未加载文件");
}
```

Expected behavior: if replay is running, it stops; the loaded filename and progress are cleared; next Start uses live CAN data only.

- [ ] **Step 3: Simplify replay progress completion handling**

In `OnReplayProgressChanged()`, keep progress updates, but when playback finishes do not reset to a fake play-button workflow. Replace the final block with:

```csharp
if (!_replayPlayer.IsPlaying)
{
    IsReplayPlaying = false;
    IsReplayPaused = false;
    ReplayPlayButtonText = "▶ 播放";
    ReplayStatusText = $"回放完成 ({_replayPlayer.TotalFrames} 帧)";
}
```

If this exact block already exists, leave it unchanged.

- [ ] **Step 4: Update Start() to auto-play a loaded replay file**

In `Start()`, after these existing lines:

```csharp
_canBus.FrameReceived += OnFrameReceived;
_flushTimer.Start();
IsRunning = true;
StatusText = "监控中";
```

add:

```csharp
if (HasReplayData)
{
    _replayPlayer.Play();
    IsReplayPlaying = true;
    IsReplayPaused = false;
    ReplayPlayButtonText = "⏸ 暂停";
    ReplayStatusText = "回放中...";
}
```

This ensures chart subscription/timer starts before replay frames are emitted.

- [ ] **Step 5: Update Stop() to stop replay too**

In `Stop()`, after `FlushPendingPoints();`, add:

```csharp
if (HasReplayData)
{
    _replayPlayer.Stop();
    ResetReplayState($"已停止 (0/{ReplayTotalFrames})");
}
```

Keep existing chart stop lines:

```csharp
IsRunning = false;
StatusText = "已停止";
```

Expected behavior: pressing top Stop stops chart monitoring and returns replay to the beginning if a file is loaded.

- [ ] **Step 6: Keep old ReplayPlay/ReplayStop commands for compatibility or remove only if safe**

Because removing generated commands can break stale bindings or tests, keep the existing `ReplayPlay()` and `ReplayStop()` methods unless they cause conflicts. They will no longer be referenced from `FrameTrendWindow.xaml` after Task 2.

- [ ] **Step 7: Build the WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 2: Update replay controls in XAML

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml:44-62`

- [ ] **Step 1: Replace replay button group**

In `FrameTrendWindow.xaml`, replace the existing replay buttons section:

```xml
<Button Content="加载文件" Command="{Binding LoadReplayFileCommand}"
        Style="{StaticResource BtnSecondary}" Width="74" Padding="12,5" Margin="0,0,6,0"/>

<Button Content="{Binding ReplayPlayButtonText}" Command="{Binding ReplayPlayCommand}"
        Width="74" Padding="12,5" Margin="0,0,6,0"
        Style="{StaticResource BtnPrimary}"/>

<Button Content="停止" Command="{Binding ReplayStopCommand}"
        Style="{StaticResource BtnDanger}" Width="60" Padding="12,5" Margin="0,0,12,0"/>
```

with:

```xml
<Button Content="加载文件" Command="{Binding LoadReplayFileCommand}"
        Style="{StaticResource BtnSecondary}" Width="74" Padding="12,5" Margin="0,0,6,0"/>

<Button Content="关闭文件" Command="{Binding CloseReplayFileCommand}"
        Style="{StaticResource BtnGhost}" Width="74" Padding="12,5" Margin="0,0,12,0"/>
```

Do not set fixed `Height`; keep existing padding style.

- [ ] **Step 2: Build the WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 3: Verify behavior and regression safety

**Files:**
- No production code changes expected.

- [ ] **Step 1: Run WPF project build**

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

Expected: all existing tests pass.

- [ ] **Step 4: Manual UI verification**

Verify these UI behaviors manually:

1. Open “帧数据曲线监控”.
2. Confirm replay area has `加载文件` and `关闭文件`, and no separate replay `播放/暂停` or replay `停止` buttons.
3. Without loading a file, click top `开始`; expected: chart monitors real received CAN frames only.
4. Click top `停止`; expected: monitoring stops.
5. Load a replay file; expected: file name and loaded frame count appear.
6. Click top `开始`; expected: chart starts and replay begins automatically.
7. Click top `停止`; expected: chart stops and replay returns to progress `0/总帧数`.
8. Load a file, click `关闭文件`; expected: file name clears, status returns to `未加载文件`, and later top `开始` uses live CAN only.

- [ ] **Step 5: Do not push**

Do not run `git push`. User explicitly requested local changes only.

---

## Self-Review

Spec coverage:
- Remove replay play/stop buttons: Task 2.
- Start begins replay if loaded and otherwise real CAN charting: Task 1 Step 4.
- Stop stops replay and charting: Task 1 Step 5.
- Add close file/unload action: Task 1 Step 2 and Task 2 Step 1.
- No remote push: Task 3 Step 5.

Placeholder scan:
- No TBD/TODO/fill-in placeholders.
- Exact files, code snippets, commands, and expected behaviors are included.

Type consistency:
- `CloseReplayFileCommand` is generated by `[RelayCommand] private void CloseReplayFile()`.
- Existing `HasReplayData`, `ReplayFileName`, `ReplayTotalFrames`, `ReplayCurrentFrame`, and `ReplayStatusText` names match current `FrameTrendViewModel`.
