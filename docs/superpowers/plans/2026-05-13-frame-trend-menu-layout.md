# Frame Trend Menu Layout Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Reorganize the curve monitor UI by replacing crowded toolbar buttons with a Windows-style grouped menu bar.

**Architecture:** Keep existing commands and code-behind handlers; only restructure `FrameTrendWindow.xaml` layout. The menu bar groups operations into Monitor, Channel, File, and Options menus, while the second row keeps only status and numeric settings.

**Tech Stack:** WPF XAML, existing MVVM commands, existing code-behind click handlers for file dialogs.

---

## File Map

- Modify `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml`
  - Replace top button toolbar with a `Menu`.
  - Move action buttons into grouped `MenuItem`s.
  - Move checkbox options into menu items.
  - Simplify second row to file/status/settings only.

No ViewModel changes are required. No remote push should be performed.

---

### Task 1: Replace crowded top toolbar with grouped menu bar

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml:14-38`

- [ ] **Step 1: Replace the top toolbar Border contents**

In `FrameTrendWindow.xaml`, replace the current top operation bar block:

```xml
<!-- 顶部操作栏 -->
<Border Grid.Row="0" Background="{StaticResource BgCard}"
        BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
        CornerRadius="3" Padding="8,6" Margin="0,0,0,6">
    <StackPanel Orientation="Horizontal">
        ...buttons and StatusText...
    </StackPanel>
</Border>
```

with this menu bar:

```xml
<!-- 菜单栏 -->
<Border Grid.Row="0" Background="{StaticResource BgCard}"
        BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
        CornerRadius="3" Padding="0" Margin="0,0,0,6">
    <Menu Background="Transparent" Padding="2,0">
        <MenuItem Header="监控">
            <MenuItem Header="开始" Command="{Binding StartCommand}"/>
            <MenuItem Header="停止" Command="{Binding StopCommand}"/>
            <Separator/>
            <MenuItem Header="清空" Command="{Binding ClearCommand}"/>
            <MenuItem Header="自适应" Command="{Binding AutoFitCommand}"/>
        </MenuItem>

        <MenuItem Header="通道">
            <MenuItem Header="通道设置" Command="{Binding OpenChannelConfigCommand}"/>
        </MenuItem>

        <MenuItem Header="文件">
            <MenuItem Header="加载回放文件" Command="{Binding LoadReplayFileCommand}"/>
            <MenuItem Header="关闭回放文件" Command="{Binding CloseReplayFileCommand}"/>
            <Separator/>
            <MenuItem Header="保存数据为 CSV" Click="ExportDecodedCsv_Click"/>
            <MenuItem Header="导出曲线图" Click="ExportCurveImage_Click"/>
        </MenuItem>

        <MenuItem Header="选项">
            <MenuItem Header="CSV保存全部解码帧"
                      IsCheckable="True"
                      IsChecked="{Binding SaveAllDecodedFramesToCsv}"/>
            <MenuItem Header="抗尖峰自适应(P1~P99)"
                      IsCheckable="True"
                      IsChecked="{Binding RobustAutoFit}"/>
        </MenuItem>
    </Menu>
</Border>
```

This keeps all existing commands/handlers while removing the crowded button row.

- [ ] **Step 2: Build WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 2: Simplify parameter/status row

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml:40-82`

- [ ] **Step 1: Replace second row WrapPanel contents**

In `FrameTrendWindow.xaml`, replace the current second row `WrapPanel` contents that include `加载文件`, `关闭文件`, CSV option checkbox, and robust autofit checkbox with this simplified content:

```xml
<WrapPanel>
    <TextBlock Text="回放文件" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding ReplayFileName}" Width="140" VerticalAlignment="Center"
               TextTrimming="CharacterEllipsis" Margin="0,0,8,0"/>

    <TextBlock Text="回放状态" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding ReplayStatusText}" Foreground="{StaticResource TextSecondary}"
               Width="150" TextTrimming="CharacterEllipsis"
               VerticalAlignment="Center" Margin="0,0,12,0"/>

    <TextBlock Text="采样间隔" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBox Text="{Binding SampleIntervalMs, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
             Width="64" Padding="6,5" Margin="0,0,4,0"/>
    <TextBlock Text="ms" Style="{StaticResource UnitSuffix}" Margin="0,0,10,0"/>

    <TextBlock Text="最大点数" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBox Text="{Binding MaxPoints, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"
             Width="64" Padding="6,5" Margin="0,0,12,0"/>

    <TextBlock Text="监控状态" Style="{StaticResource FieldLabel}" Width="60"
               VerticalAlignment="Center"/>
    <TextBlock Text="{Binding StatusText}" Foreground="{StaticResource TextSecondary}"
               VerticalAlignment="Center"/>
</WrapPanel>
```

Do not set fixed `Height` on inputs. Keep TextBox `Padding="6,5"`.

- [ ] **Step 2: Build WPF project**

Run:

```bash
dotnet build "D:/C#prj/MotorTester/src/MotorTester.Wpf/MotorTester.Wpf.csproj"
```

Expected: build succeeds with 0 errors.

---

### Task 3: Verify layout and behavior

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

1. Top row shows menu groups: `监控`, `通道`, `文件`, `选项`.
2. No crowded top action buttons remain.
3. `监控 > 开始/停止/清空/自适应` trigger the same commands as before.
4. `通道 > 通道设置` opens channel config.
5. `文件 > 加载回放文件/关闭回放文件/保存数据为 CSV/导出曲线图` trigger their existing actions.
6. `选项 > CSV保存全部解码帧` toggles `SaveAllDecodedFramesToCsv`.
7. `选项 > 抗尖峰自适应(P1~P99)` toggles `RobustAutoFit`.
8. Second row only shows replay file/status, sample interval, max points, and monitor status.

- [ ] **Step 4: Do not push**

Do not run `git push`. User only requested local modification.

---

## Self-Review

Spec coverage:
- Windows-style menu grouping: Task 1.
- Button clutter removed: Task 1 removes top buttons; Task 2 removes second-row replay/action buttons.
- Categories match approved design: Monitor, Channel, File, Options in Task 1.
- Status/settings remain visible: Task 2.
- No remote upload: Task 3 Step 4.

Placeholder scan:
- No TBD/TODO/fill-in placeholders.
- Exact XAML blocks and commands are included.

Type consistency:
- All command names already exist: `StartCommand`, `StopCommand`, `ClearCommand`, `AutoFitCommand`, `OpenChannelConfigCommand`, `LoadReplayFileCommand`, `CloseReplayFileCommand`.
- Existing code-behind handlers remain: `ExportDecodedCsv_Click`, `ExportCurveImage_Click`.
- Existing boolean properties remain: `SaveAllDecodedFramesToCsv`, `RobustAutoFit`.
