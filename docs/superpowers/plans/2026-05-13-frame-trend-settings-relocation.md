# Frame Trend Settings Relocation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Move sample interval and max point settings from the main curve monitor window into the channel parameter settings window, leaving only replay/status information in the main interface and making the menu bar visually taller.

**Architecture:** Keep bindings on the existing `FrameTrendViewModel`; only move XAML controls between existing windows. `FrameTrendWindow` remains the monitoring surface, while `ChannelConfigWindow` becomes the place for both channel decode parameters and display/sampling parameters.

**Tech Stack:** WPF XAML, existing MVVM bindings, existing `ChannelConfigWindow` and `FrameTrendWindow`.

---

## File Map

- Modify `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml`
  - Remove `SampleIntervalMs` and `MaxPoints` controls from the main status row.
  - Keep only replay file, replay status, and monitor status.
  - Increase menu bar visual height with padding/min height.
- Modify `src/MotorTester.Wpf/Views/ChannelConfigWindow.xaml`
  - Increase window height.
  - Add display/sampling settings row with `SampleIntervalMs` and `MaxPoints` controls.

No ViewModel changes are required. No remote push should be performed.

---

### Task 1: Adjust main curve monitor menu and status row

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml:14-82`

- [ ] **Step 1: Increase menu bar height**

In `FrameTrendWindow.xaml`, change the top menu border and menu from:

```xml
<Border Grid.Row="0" Background="{StaticResource BgCard}"
        BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
        CornerRadius="3" Padding="0" Margin="0,0,0,6">
    <Menu Background="Transparent" Padding="2,0">
```

to:

```xml
<Border Grid.Row="0" Background="{StaticResource BgCard}"
        BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
        CornerRadius="3" Padding="4,3" Margin="0,0,0,6">
    <Menu Background="Transparent" Padding="2,0" MinHeight="30">
```

- [ ] **Step 2: Give top-level menu items more vertical padding**

Update the four top-level menu item openings from:

```xml
<MenuItem Header="监控">
<MenuItem Header="通道">
<MenuItem Header="文件">
<MenuItem Header="选项">
```

to:

```xml
<MenuItem Header="监控" Padding="12,5">
<MenuItem Header="通道" Padding="12,5">
<MenuItem Header="文件" Padding="12,5">
<MenuItem Header="选项" Padding="12,5">
```

Do not change sub-menu item commands.

- [ ] **Step 3: Simplify main status row**

Replace the entire second row `WrapPanel` content with this block:

```xml
<WrapPanel>
    <TextBlock Text="回放文件" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding ReplayFileName}" Width="180" VerticalAlignment="Center"
               TextTrimming="CharacterEllipsis" Margin="0,0,12,0"/>

    <TextBlock Text="回放状态" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding ReplayStatusText}" Foreground="{StaticResource TextSecondary}"
               Width="180" TextTrimming="CharacterEllipsis"
               VerticalAlignment="Center" Margin="0,0,16,0"/>

    <TextBlock Text="监控状态" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding StatusText}" Foreground="{StaticResource TextSecondary}"
               VerticalAlignment="Center"/>
</WrapPanel>
```

This removes the main-window `SampleIntervalMs` and `MaxPoints` inputs.

- [ ] **Step 4: Build WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 2: Add display/sampling settings to channel parameter window

**Files:**
- Modify: `src/MotorTester.Wpf/Views/ChannelConfigWindow.xaml:1-134`

- [ ] **Step 1: Increase channel config window height**

In `ChannelConfigWindow.xaml`, change the window attributes from:

```xml
Title="通道参数设置" Height="320" Width="840" MinWidth="740" MinHeight="260"
```

to:

```xml
Title="通道参数设置" Height="380" Width="840" MinWidth="740" MinHeight="320"
```

- [ ] **Step 2: Add a row for display/sampling settings**

In the root inner `Grid.RowDefinitions`, change:

```xml
<RowDefinition Height="Auto"/>
<RowDefinition Height="Auto"/>
<RowDefinition Height="*"/>
```

to:

```xml
<RowDefinition Height="Auto"/>
<RowDefinition Height="Auto"/>
<RowDefinition Height="Auto"/>
<RowDefinition Height="*"/>
```

- [ ] **Step 3: Insert display/sampling settings row before close button**

After the second channel grid (`</Grid>` ending the row with channel 3/4) and before the `<!-- 关闭按钮 -->` comment, insert:

```xml
<!-- 显示 / 采样设置 -->
<Border Grid.Row="2" BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
        CornerRadius="2" Padding="8" Margin="0,0,0,10">
    <WrapPanel>
        <TextBlock Text="显示/采样设置" FontWeight="Bold" Foreground="{StaticResource TextPrimary}"
                   VerticalAlignment="Center" Margin="0,0,16,0"/>

        <TextBlock Text="采样间隔" Style="{StaticResource FieldLabel}" Width="60"
                   VerticalAlignment="Center"/>
        <TextBox Text="{Binding SampleIntervalMs, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                 Width="64" Padding="6,5" Margin="0,0,4,0"/>
        <TextBlock Text="ms" Style="{StaticResource UnitSuffix}" Margin="0,0,16,0"/>

        <TextBlock Text="最大点数" Style="{StaticResource FieldLabel}" Width="60"
                   VerticalAlignment="Center"/>
        <TextBox Text="{Binding MaxPoints, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
                 Width="72" Padding="6,5"/>
    </WrapPanel>
</Border>
```

Do not add fixed `Height` to inputs.

- [ ] **Step 4: Move close button to row 3**

Change the close button from:

```xml
<Button Grid.Row="2" Content="关闭" Click="Close_Click"
```

to:

```xml
<Button Grid.Row="3" Content="关闭" Click="Close_Click"
```

- [ ] **Step 5: Build WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 3: Verify behavior and local-only requirement

**Files:**
- No production code changes expected.

- [ ] **Step 1: Run full solution build**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/MotorTester.slnx"
```

Expected: build succeeds with 0 errors.

- [ ] **Step 2: Run core tests**

Run:

```bash
dotnet test "D:/C#prj/MotorTester/tests/MotorTester.Core.Tests/MotorTester.Core.Tests.csproj"
```

Expected: all existing tests pass.

- [ ] **Step 3: Manual UI verification**

Run the WPF app and verify:

1. Curve monitor menu bar height is visually coordinated with the card layout and no longer appears too small.
2. Main status row only shows `回放文件`, `回放状态`, and `监控状态`.
3. `采样间隔` and `最大点数` no longer appear in the main curve monitor window.
4. Open `通道 > 通道设置`.
5. Channel parameter settings window contains `显示/采样设置` with `采样间隔` and `最大点数`.
6. Editing those values in the channel parameter settings window updates the same `SampleIntervalMs` and `MaxPoints` bindings used by monitoring.
7. No input has fixed `Height`; DPI scaling remains safe.

- [ ] **Step 4: Do not push**

Do not run `git push`. User requested local modification only.

---

## Self-Review

Spec coverage:
- Move sample/max settings into channel parameter settings: Task 2.
- Main interface keeps replay file, replay status, monitor status only: Task 1.
- Menu bar height adjustment: Task 1.
- No remote push: Task 3.

Placeholder scan:
- No TBD/TODO/fill-in placeholders.
- Exact XAML snippets and commands are included.

Type consistency:
- `SampleIntervalMs`, `MaxPoints`, `ReplayFileName`, `ReplayStatusText`, and `StatusText` are existing `FrameTrendViewModel` properties.
- `ChannelConfigWindow` shares the same DataContext as `FrameTrendWindow`, so bindings resolve without ViewModel changes.
