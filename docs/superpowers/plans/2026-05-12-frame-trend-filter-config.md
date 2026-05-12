# 帧曲线滤波ID设置 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a standalone filter ID config sub-window for the frame trend monitoring window, with two filter modes (single ID / ID range), add/delete list management, and enable/disable toggle.

**Architecture:** New `FrameTrendFilterItem` model + `FrameTrendFilterViewModel` owned by `FrameTrendViewModel`. Filter logic checked in `OnFrameReceived` before processing. Sub-window opens modal-like via `Owner = FrameTrendWindow`.

**Tech Stack:** WPF .NET 9, CommunityToolkit.Mvvm, MVVM pattern

---

### Task 1: Add FrameTrendFilterItem model

**Files:**
- Create: `src/MotorTester.Wpf/ViewModels/FrameTrendFilterItem.cs`

```csharp
using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;

public enum FilterMode
{
    Single,  // 标准明确ID — only StartId used
    Range    // 标准ID组 — StartId ~ EndId range
}

public partial class FrameTrendFilterItem : ObservableObject
{
    [ObservableProperty] private FilterMode _mode = FilterMode.Single;
    [ObservableProperty] private string _startId = "000";
    [ObservableProperty] private string _endId = "7FF";
    [ObservableProperty] private string _modeName = "标准明确ID";

    partial void OnModeChanged(FilterMode value)
    {
        ModeName = value == FilterMode.Single ? "标准明确ID" : "标准ID组";
    }

    /// <summary>Returns true if the given CAN ID passes this filter rule.</summary>
    public bool IsMatch(uint id)
    {
        try
        {
            uint start = Convert.ToUInt32(StartId.Trim(), 16);
            if (Mode == FilterMode.Single)
                return id == start;
            uint end = Convert.ToUInt32(EndId.Trim(), 16);
            return id >= start && id <= end;
        }
        catch { return false; }
    }
}
```

- [ ] **Step 1:** Create the file

- [ ] **Step 2:** Build to verify

Run: `dotnet build "MotorTester.slnx"` — expect 0 errors

---

### Task 2: Add FrameTrendFilterViewModel

**Files:**
- Create: `src/MotorTester.Wpf/ViewModels/FrameTrendFilterViewModel.cs`

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MotorTester.Wpf.ViewModels;

public partial class FrameTrendFilterViewModel : ObservableObject
{
    [ObservableProperty] private FrameTrendFilterItem? _selectedItem;
    [ObservableProperty] private FilterMode _currentMode = FilterMode.Single;
    [ObservableProperty] private string _inputStartId = "000";
    [ObservableProperty] private string _inputEndId = "7FF";

    /// <summary>Filter enable state — shared with the parent FrameTrendViewModel.</summary>
    [ObservableProperty] private bool _isFilterEnabled;

    public ObservableCollection<FrameTrendFilterItem> FilterItems { get; } = new();

    public event Action? CloseRequested;
    public event Action? FilterChanged;

    [RelayCommand]
    private void AddItem()
    {
        var item = new FrameTrendFilterItem
        {
            Mode = CurrentMode,
            StartId = InputStartId,
            EndId = InputEndId
        };
        FilterItems.Add(item);
        FilterChanged?.Invoke();
    }

    [RelayCommand]
    private void RemoveItem()
    {
        if (SelectedItem != null)
        {
            FilterItems.Remove(SelectedItem);
            FilterChanged?.Invoke();
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    public bool IsFrameAllowed(uint id)
    {
        if (!IsFilterEnabled) return true;
        if (FilterItems.Count == 0) return false;
        return FilterItems.Any(item => item.IsMatch(id));
    }
}
```

- [ ] **Step 1:** Create the file

- [ ] **Step 2:** Build to verify

---

### Task 3: Create FrameTrendFilterWindow XAML

**Files:**
- Create: `src/MotorTester.Wpf/Views/FrameTrendFilterWindow.xaml`
- Create: `src/MotorTester.Wpf/Views/FrameTrendFilterWindow.xaml.cs`

```xml
<Window x:Class="MotorTester.Wpf.Views.FrameTrendFilterWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="滤波ID设置" Width="480" Height="380" MinWidth="400" MinHeight="320"
        ResizeMode="NoResize" WindowStartupLocation="CenterOwner"
        Background="{StaticResource BgPage}">
    <Grid Margin="12">
        <Grid.RowDefinitions>
            <RowDefinition Height="*"/>
            <RowDefinition Height="Auto"/>
        </Grid.RowDefinitions>

        <!-- 滤波列表 -->
        <Border Grid.Row="0" Background="{StaticResource BgCard}"
                BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
                CornerRadius="3" Padding="6" Margin="0,0,0,10">
            <DataGrid ItemsSource="{Binding FilterItems}" AutoGenerateColumns="False"
                      CanUserAddRows="False" SelectedItem="{Binding SelectedItem}"
                      IsReadOnly="True" HeadersVisibility="Column"
                      FontFamily="{StaticResource FontMono}" FontSize="12"
                      RowHeight="24">
                <DataGrid.Columns>
                    <DataGridTextColumn Header="模式" Binding="{Binding ModeName}" Width="100"/>
                    <DataGridTextColumn Header="起始ID" Binding="{Binding StartId}" Width="*"/>
                    <DataGridTextColumn Header="结束ID" Binding="{Binding EndId}" Width="*"/>
                </DataGrid.Columns>
            </DataGrid>
        </Border>

        <!-- 底部控制区 -->
        <Border Grid.Row="1" Background="{StaticResource BgCard}"
                BorderBrush="{StaticResource BorderLight}" BorderThickness="1"
                CornerRadius="3" Padding="10,8">
            <StackPanel>
                <!-- 参数输入行 -->
                <StackPanel Orientation="Horizontal" Margin="0,0,0,8">
                    <TextBlock Text="模式" Style="{StaticResource FieldLabel}" Width="36"
                               VerticalAlignment="Center"/>
                    <ComboBox SelectedIndex="{Binding CurrentMode, Converter={x:Null}}"
                              Width="100" Margin="0,0,10,0" FontFamily="{StaticResource FontUI}"
                              VerticalAlignment="Center">
                        <ComboBoxItem IsSelected="True">标准明确ID</ComboBoxItem>
                        <ComboBoxItem>标准ID组</ComboBoxItem>
                    </ComboBox>

                    <TextBlock Text="起始ID" Style="{StaticResource FieldLabel}" Width="44"
                               VerticalAlignment="Center"/>
                    <TextBox Text="{Binding InputStartId}" Width="62" Padding="6,5" Margin="0,0,10,0"
                             FontFamily="{StaticResource FontMono}"/>

                    <TextBlock Text="结束ID" Style="{StaticResource FieldLabel}" Width="44"
                               VerticalAlignment="Center"/>
                    <TextBox Text="{Binding InputEndId}" Width="62" Padding="6,5" Margin="0,0,10,0"
                             FontFamily="{StaticResource FontMono}"/>

                    <Button Content="添加" Command="{Binding AddItemCommand}"
                            Style="{StaticResource BtnPrimary}" Width="56" Padding="10,5" Margin="0,0,4,0"/>
                    <Button Content="删除" Command="{Binding RemoveItemCommand}"
                            Style="{StaticResource BtnDanger}" Width="56" Padding="10,5"/>
                </StackPanel>

                <!-- 底部：开启滤波 + 关闭按钮 -->
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="Auto"/>
                        <ColumnDefinition Width="*"/>
                        <ColumnDefinition Width="Auto"/>
                    </Grid.ColumnDefinitions>

                    <CheckBox Grid.Column="0" Content="开启滤波" IsChecked="{Binding IsFilterEnabled}"
                              VerticalAlignment="Center"/>
                    <Button Grid.Column="2" Content="关闭" Command="{Binding CloseCommand}"
                            Style="{StaticResource BtnGhost}" Width="60" Padding="12,5"/>
                </Grid>
            </StackPanel>
        </Border>
    </Grid>
</Window>
```

```csharp
using System.Windows;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class FrameTrendFilterWindow : Window
{
    public FrameTrendFilterWindow(FrameTrendFilterViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += () => Close();
    }
}
```

- [ ] **Step 1:** Create the XAML file
- [ ] **Step 2:** Create the code-behind file
- [ ] **Step 3:** Build to verify

---

### Task 4: Integrate filter into FrameTrendWindow

**Files:**
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml`
- Modify: `src/MotorTester.Wpf/Views/FrameTrendWindow.xaml.cs`
- Modify: `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`

**4a: Add filter button to FrameTrendWindow.xaml toolbar**

In the top toolbar StackPanel, add after the "自适应" button:

```xml
                <Button Content="滤波设置" Command="{Binding OpenFilterConfigCommand}"
                        Style="{StaticResource BtnSecondary}" Width="77" Margin="0,0,8,0"/>
```

**4b: Wire up filter window in FrameTrendWindow.xaml.cs**

Add after the ChannelConfigWindow pattern:

```csharp
    private FrameTrendFilterWindow? _filterWindow;

    // In OnDataContextChanged, subscribe/unsubscribe:
    // .NewValue is FrameTrendViewModel newVm → also newVm.FilterConfigRequested += OpenFilterWindow;
    // .OldValue is FrameTrendViewModel oldVm → also oldVm.FilterConfigRequested -= OpenFilterWindow;

    private void OpenFilterWindow()
    {
        if (_filterWindow is { IsLoaded: true })
        {
            _filterWindow.Activate();
            return;
        }
        _filterWindow = new FrameTrendFilterWindow(FilterVm) { Owner = this };
        _filterWindow.Closed += (_, _) => _filterWindow = null;
        _filterWindow.Show();
    }
```

**4c: Add filter support to FrameTrendViewModel.cs**

```csharp
    // New property — the filter ViewModel
    public FrameTrendFilterViewModel FilterVm { get; } = new();

    // New event for filter window
    public event Action? FilterConfigRequested;

    // New command
    [RelayCommand]
    private void OpenFilterConfig() => FilterConfigRequested?.Invoke();

    // Modify OnFrameReceived — add filter check before processing
    // Inside OnFrameReceived, after the channel loop check, add:
    // if (!FilterVm.IsFrameAllowed(frame.Id)) continue;
```

Update `FlushPendingPoints` to use `FilterVm.FilterChanged` — but actually `FilterVm.IsFrameAllowed` reads from `FilterItems` which changes immediately on Add/Remove, so `OnFrameReceived` always sees latest state.

- [ ] **Step 1:** Edit FrameTrendWindow.xaml — add "滤波设置" button
- [ ] **Step 2:** Edit FrameTrendViewModel.cs — add `FilterVm`, `FilterConfigRequested`, `OpenFilterConfig` command, filter check in `OnFrameReceived`
- [ ] **Step 3:** Edit FrameTrendWindow.xaml.cs — wire up filter window
- [ ] **Step 4:** Build to verify

---

### Task 5: Handle ComboBox mode switching

The current XAML uses ComboBox with static items but no binding to `CurrentMode`. Need to add proper mode switching:

**Option A:** Use a converter (simpler)
**Option B:** Use ComboBox with string items and convert in ViewModel

Use Option A — add a value converter for ComboBox SelectedIndex → FilterMode:

Actually, simpler: use three bindings. The ComboBox SelectedIndex → int conversion is simpler — track `SelectedModeIndex` instead of `CurrentMode`:

```csharp
[ObservableProperty] private int _selectedModeIndex;

partial void OnSelectedModeIndexChanged(int value)
{
    CurrentMode = value == 0 ? FilterMode.Single : FilterMode.Range;
}
```

Update XAML:
```xml
<ComboBox SelectedIndex="{Binding SelectedModeIndex}"
          Width="100" Margin="0,0,10,0" FontFamily="{StaticResource FontUI}"
          VerticalAlignment="Center">
```

And in the XY direction for EndId disable — not needed since `IsMatch` already handles Single mode correctly; the user mentioned "结束帧变灰" — I'll keep both inputs always visible for simplicity; the correct behavior of Single mode (ignoring EndId) is handled in `IsMatch`.

- [ ] **Step 1:** Update `FrameTrendFilterViewModel` to add `SelectedModeIndex` property
- [ ] **Step 2:** Update XAML ComboBox binding
- [ ] **Step 3:** Build to verify
