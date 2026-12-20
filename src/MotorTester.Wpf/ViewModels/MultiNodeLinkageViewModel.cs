using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.IO;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class MultiNodeLinkageViewModel : ObservableObject, IDisposable
{
    private readonly IMultiNodeCoordinator _coordinator;
    private readonly INodeWorkspaceManager _workspaceManager;
    private readonly IUiDispatcher _dispatcher;
    private readonly ISettingsService _settings;

    [ObservableProperty] private string _jogVelocity = "100";
    [ObservableProperty] private string _positionTolerance = "100";
    [ObservableProperty] private string _positionVelocity = "500";
    [ObservableProperty] private string _positionAccelMs = "100";
    [ObservableProperty] private string _positionDecelMs = "100";
    [ObservableProperty] private string _positionCycles = "0";
    [ObservableProperty] private int _selectedJogAxis;
    [ObservableProperty] private int _selectedControlAxis;
    [ObservableProperty] private string _log = "";
    [ObservableProperty] private bool _isRecordingLog;
    [ObservableProperty] private string _logFilePath = "";
    private LogFileRecorder? _logRecorder;

    partial void OnIsRecordingLogChanged(bool value)
    {
        if (value)
        {
            if (_logRecorder is not null)
                return;
            _logRecorder = new LogFileRecorder("多节点联动日志", null, DateTime.Now);
            _logRecorder.FileChanged += OnLogFileChanged;
            _logRecorder.SetBaseline(Log);
            OnLogFileChanged(_logRecorder.Start());
        }
        else
        {
            StopLogRecorder();
        }
    }

    partial void OnLogChanged(string value) => _logRecorder?.WriteDelta(value);

    private void OnLogFileChanged(string path) => LogFilePath = path;

    private void StopLogRecorder()
    {
        if (_logRecorder is null)
            return;
        _logRecorder.FileChanged -= OnLogFileChanged;
        _logRecorder.Dispose();
        _logRecorder = null;
        LogFilePath = string.Empty;
    }

    public ObservableCollection<AxisMappingItem> AxisMappings { get; } = new();
    public ObservableCollection<PositionRow> PositionList { get; } = new();
    public ObservableCollection<TpdoMonitorItem> TpdoMonitors { get; } = new();
    public List<string> JogAxisOptions { get; } = new();
    public List<string> ControlAxisOptions { get; } = new() { "全部轴" };

    public MultiNodeLinkageViewModel(
        IMultiNodeCoordinator coordinator,
        INodeWorkspaceManager workspaceManager,
        IUiDispatcher dispatcher,
        ISettingsService settings)
    {
        _coordinator = coordinator;
        _workspaceManager = workspaceManager;
        _dispatcher = dispatcher;
        _settings = settings;

        var cfg = settings.Current.MultiNodeLinkage ?? new MultiNodeLinkageConfig();
        JogVelocity = cfg.JogVelocity.ToString();
        PositionTolerance = cfg.PositionTolerance.ToString();
        PositionVelocity = cfg.PositionVelocity.ToString();
        PositionAccelMs = cfg.PositionAccelMs.ToString();
        PositionDecelMs = cfg.PositionDecelMs.ToString();

        _coordinator.StatusChanged += msg => AppendLog(msg);

        for (int i = 1; i <= 6; i++)
        {
            AxisMappings.Add(new AxisMappingItem { AxisNumber = i });
            TpdoMonitors.Add(new TpdoMonitorItem { AxisNumber = i });
            JogAxisOptions.Add($"轴{i}");
            ControlAxisOptions.Add($"轴{i}");
        }

        _workspaceManager.Workspaces.CollectionChanged += (_, _) => { UpdateAvailableNodes(); UpdateTpdoMonitors(); };
        foreach (var mapping in AxisMappings)
            mapping.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AxisMappingItem.SelectedNodeId)) { UpdateAvailableNodes(); UpdateTpdoMonitors(); } };

        UpdateAvailableNodes();
    }

    private void UpdateAvailableNodes()
    {
        var detectedNodes = _workspaceManager.Workspaces.Select(w => w.NodeId).ToHashSet();
        var mappedNodes = AxisMappings.Where(m => m.SelectedNodeId.HasValue).Select(m => m.SelectedNodeId!.Value).ToHashSet();

        _dispatcher.Invoke(() =>
        {
            foreach (var mapping in AxisMappings)
            {
                var available = detectedNodes.Where(n => n == mapping.SelectedNodeId || !mappedNodes.Contains(n)).OrderBy(n => n).ToList();

                if (!mapping.AvailableNodes.SequenceEqual(available))
                {
                    var current = mapping.SelectedNodeId;
                    mapping.AvailableNodes.Clear();
                    foreach (var node in available)
                        mapping.AvailableNodes.Add(node);
                    mapping.SelectedNodeId = current;
                }
            }
        });
    }

    private void UpdateTpdoMonitors()
    {
        foreach (var mapping in AxisMappings)
        {
            var item = TpdoMonitors.FirstOrDefault(m => m.AxisNumber == mapping.AxisNumber);
            if (item == null) continue;

            if (!mapping.SelectedNodeId.HasValue)
            {
                item.Handler = null;
                continue;
            }

            var ws = _workspaceManager.Workspaces.FirstOrDefault(w => w.NodeId == mapping.SelectedNodeId.Value);
            if (ws != null)
            {
                item.Handler = ws.MotorControl;
                UpdateTpdoData(mapping.AxisNumber, ws.MotorControl);
            }
        }
    }

    private void UpdateTpdoData(int axisNumber, MotorControlViewModel motor)
    {
        var item = TpdoMonitors.FirstOrDefault(m => m.AxisNumber == axisNumber);
        if (item == null) return;
        item.Position = motor.UserPosition;
        item.Velocity = motor.ActualVelocity;
        item.Current = motor.ActualCurrentText;
        item.Torque = motor.ActualTorque;
        item.CoilTemp = motor.CoilTemperature;
        item.ModuleTemp = motor.ModuleTemperature;
        item.AlarmCode = motor.AlarmCodeText;
    }

    private Dictionary<int, byte> GetAxisMapping()
    {
        return AxisMappings
            .Where(m => m.SelectedNodeId.HasValue)
            .ToDictionary(m => m.AxisNumber, m => m.SelectedNodeId!.Value);
    }

    private byte[] GetSelectedNodes()
    {
        if (SelectedControlAxis == 0)
            return GetAxisMapping().Values.Distinct().ToArray();
        var mapping = AxisMappings.FirstOrDefault(m => m.AxisNumber == SelectedControlAxis);
        return mapping?.SelectedNodeId.HasValue == true ? new[] { mapping.SelectedNodeId.Value } : Array.Empty<byte>();
    }

    private void AppendLog(string msg)
    {
        _dispatcher.Invoke(() =>
        {
            var lines = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add($"{DateTime.Now:HH:mm:ss}  {msg}");
            if (lines.Count > 200) lines.RemoveAt(0);
            Log = string.Join('\n', lines);
        });
    }

    [RelayCommand]
    private void ClearAxisMapping()
    {
        foreach (var mapping in AxisMappings)
            mapping.SelectedNodeId = null;
        foreach (var monitor in TpdoMonitors)
        {
            monitor.Handler = null;
            monitor.Position = 0;
            monitor.Velocity = 0;
            monitor.Current = "0.0";
            monitor.Torque = 0;
            monitor.CoilTemp = 0;
            monitor.ModuleTemp = 0;
            monitor.AlarmCode = "无";
        }
        AppendLog("已清空轴号映射");
    }

    [RelayCommand]
    private void AutoMapAxis()
    {
        var nodes = _workspaceManager.Workspaces.Select(w => w.NodeId).OrderBy(n => n).ToList();
        if (nodes.Count == 0) { AppendLog("未检测到节点"); return; }

        for (int i = 0; i < Math.Min(nodes.Count, AxisMappings.Count); i++)
            AxisMappings[i].SelectedNodeId = nodes[i];

        AppendLog($"已自动映射 {Math.Min(nodes.Count, AxisMappings.Count)} 个节点");
    }


    [RelayCommand]
    private async Task SetZeroAsync()
    {
        var nodes = GetSelectedNodes();
        if (nodes.Length == 0) { AppendLog("未选择节点"); return; }
        await _coordinator.SetZeroAsync(nodes);
    }

    [RelayCommand]
    private async Task EnableAllAsync()
    {
        var nodes = GetSelectedNodes();
        if (nodes.Length == 0) { AppendLog("未选择节点"); return; }
        await _coordinator.EnableNodesAsync(nodes);
    }

    [RelayCommand]
    private async Task DisableAllAsync()
    {
        var nodes = GetSelectedNodes();
        if (nodes.Length == 0) { AppendLog("未选择节点"); return; }
        await _coordinator.DisableNodesAsync(nodes);
    }

    [RelayCommand]
    private async Task FaultResetAllAsync()
    {
        var nodes = GetSelectedNodes();
        if (nodes.Length == 0) { AppendLog("未选择节点"); return; }
        await _coordinator.FaultResetNodesAsync(nodes);
    }

    [RelayCommand]
    private async Task JogForwardAsync()
    {
        if (!int.TryParse(JogVelocity, out int rpm)) return;
        var mapping = AxisMappings.FirstOrDefault(m => m.AxisNumber == SelectedJogAxis + 1);
        if (mapping?.SelectedNodeId == null) return;
        await _coordinator.SetVelocityAsync(new[] { mapping.SelectedNodeId.Value }, rpm);
    }

    [RelayCommand]
    private async Task JogReverseAsync()
    {
        if (!int.TryParse(JogVelocity, out int rpm)) return;
        var mapping = AxisMappings.FirstOrDefault(m => m.AxisNumber == SelectedJogAxis + 1);
        if (mapping?.SelectedNodeId == null) return;
        await _coordinator.SetVelocityAsync(new[] { mapping.SelectedNodeId.Value }, -rpm);
    }

    [RelayCommand]
    private async Task JogStopAsync()
    {
        var mapping = AxisMappings.FirstOrDefault(m => m.AxisNumber == SelectedJogAxis + 1);
        if (mapping?.SelectedNodeId == null) return;
        await _coordinator.StopAsync(new[] { mapping.SelectedNodeId.Value });
    }

    [RelayCommand]
    private void RecordPosition()
    {
        var mapping = GetAxisMapping();
        if (mapping.Count == 0) { AppendLog("未映射任何轴"); return; }
        var row = new PositionRow();
        foreach (var (axis, nodeId) in mapping)
        {
            var ws = _workspaceManager.Workspaces.FirstOrDefault(w => w.NodeId == nodeId);
            if (ws != null)
                row.SetPosition(axis, ws.MotorControl.UserPosition);
        }
        PositionList.Add(row);
        AppendLog($"已记录位置点 #{PositionList.Count}");
    }

    [RelayCommand]
    private void ClearPositions()
    {
        PositionList.Clear();
        AppendLog("已清空位置列表");
    }

    [RelayCommand]
    private void StartPositionSequence()
    {
        var mapping = GetAxisMapping();
        if (mapping.Count == 0) { AppendLog("未映射任何轴"); return; }
        if (PositionList.Count == 0) { AppendLog("位置列表为空"); return; }
        if (!int.TryParse(PositionTolerance, out int tol)) { AppendLog("到位精度格式错误"); return; }
        if (!int.TryParse(PositionCycles, out int cycles)) { AppendLog("循环次数格式错误"); return; }
        if (!int.TryParse(PositionVelocity, out int vel)) { AppendLog("速度格式错误"); return; }
        if (!int.TryParse(PositionAccelMs, out int accel)) { AppendLog("加速时间格式错误"); return; }
        if (!int.TryParse(PositionDecelMs, out int decel)) { AppendLog("减速时间格式错误"); return; }
        var nodeList = mapping.Values.Distinct().ToArray();
        var list = PositionList.Select(r => r.GetPositions(mapping)).ToList();
        _coordinator.StartPositionSequence(nodeList, list, tol, cycles, vel, accel, decel);
    }

    [RelayCommand]
    private void StopPositionSequence() => _coordinator.StopPositionSequence();

    [RelayCommand]
    private void ImportPositions()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "CSV文件|*.csv|所有文件|*.*",
            Title = "导入位置数据"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            PositionList.Clear();
            var lines = File.ReadAllLines(dialog.FileName);
            foreach (var line in lines.Skip(1))
            {
                var parts = line.Split(',');
                if (parts.Length < 6) continue;
                var row = new PositionRow();
                if (int.TryParse(parts[0], out int v1)) row.Axis1 = v1;
                if (int.TryParse(parts[1], out int v2)) row.Axis2 = v2;
                if (int.TryParse(parts[2], out int v3)) row.Axis3 = v3;
                if (int.TryParse(parts[3], out int v4)) row.Axis4 = v4;
                if (int.TryParse(parts[4], out int v5)) row.Axis5 = v5;
                if (int.TryParse(parts[5], out int v6)) row.Axis6 = v6;
                PositionList.Add(row);
            }
            AppendLog($"已导入 {PositionList.Count} 个位置点");
        }
        catch (Exception ex) { AppendLog($"导入失败: {ex.Message}"); }
    }

    [RelayCommand]
    private void ExportPositions()
    {
        if (PositionList.Count == 0) { AppendLog("位置列表为空"); return; }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "CSV文件|*.csv",
            Title = "导出位置数据",
            FileName = $"positions_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var lines = new List<string> { "轴1,轴2,轴3,轴4,轴5,轴6" };
            foreach (var row in PositionList)
                lines.Add($"{row.Axis1},{row.Axis2},{row.Axis3},{row.Axis4},{row.Axis5},{row.Axis6}");
            File.WriteAllLines(dialog.FileName, lines);
            AppendLog($"已导出 {PositionList.Count} 个位置点");
        }
        catch (Exception ex) { AppendLog($"导出失败: {ex.Message}"); }
    }

    public void Dispose()
    {
        StopLogRecorder();
        (_coordinator as IDisposable)?.Dispose();
    }
}

public partial class AxisMappingItem : ObservableObject
{
    public int AxisNumber { get; init; }
    [ObservableProperty] private byte? _selectedNodeId;
    public ObservableCollection<byte> AvailableNodes { get; } = new();
}

public partial class TpdoMonitorItem : ObservableObject
{
    private MotorControlViewModel? _handler;

    public int AxisNumber { get; init; }
    [ObservableProperty] private int _position;
    [ObservableProperty] private short _velocity;
    [ObservableProperty] private string _current = "0.0";
    [ObservableProperty] private short _torque;
    [ObservableProperty] private ushort _coilTemp;
    [ObservableProperty] private ushort _moduleTemp;
    [ObservableProperty] private string _alarmCode = "无";

    public MotorControlViewModel? Handler
    {
        get => _handler;
        set
        {
            if (_handler != null)
                _handler.PropertyChanged -= OnMotorPropertyChanged;
            _handler = value;
            if (_handler != null)
                _handler.PropertyChanged += OnMotorPropertyChanged;
        }
    }

    private void OnMotorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_handler == null) return;
        if (e.PropertyName == nameof(MotorControlViewModel.UserPosition)) Position = _handler.UserPosition;
        else if (e.PropertyName == nameof(MotorControlViewModel.ActualVelocity)) Velocity = _handler.ActualVelocity;
        else if (e.PropertyName == nameof(MotorControlViewModel.ActualCurrentText)) Current = _handler.ActualCurrentText;
        else if (e.PropertyName == nameof(MotorControlViewModel.ActualTorque)) Torque = _handler.ActualTorque;
        else if (e.PropertyName == nameof(MotorControlViewModel.CoilTemperature)) CoilTemp = _handler.CoilTemperature;
        else if (e.PropertyName == nameof(MotorControlViewModel.ModuleTemperature)) ModuleTemp = _handler.ModuleTemperature;
        else if (e.PropertyName == nameof(MotorControlViewModel.AlarmCodeText)) AlarmCode = _handler.AlarmCodeText;
    }
}

public partial class PositionRow : ObservableObject
{
    [ObservableProperty] private int? _axis1;
    [ObservableProperty] private int? _axis2;
    [ObservableProperty] private int? _axis3;
    [ObservableProperty] private int? _axis4;
    [ObservableProperty] private int? _axis5;
    [ObservableProperty] private int? _axis6;

    public void SetPosition(int axisNumber, int pos)
    {
        switch (axisNumber)
        {
            case 1: Axis1 = pos; break;
            case 2: Axis2 = pos; break;
            case 3: Axis3 = pos; break;
            case 4: Axis4 = pos; break;
            case 5: Axis5 = pos; break;
            case 6: Axis6 = pos; break;
        }
    }

    public Dictionary<byte, int> GetPositions(Dictionary<int, byte> axisMapping)
    {
        var dict = new Dictionary<byte, int>();
        if (Axis1.HasValue && axisMapping.TryGetValue(1, out var n1)) dict[n1] = Axis1.Value;
        if (Axis2.HasValue && axisMapping.TryGetValue(2, out var n2)) dict[n2] = Axis2.Value;
        if (Axis3.HasValue && axisMapping.TryGetValue(3, out var n3)) dict[n3] = Axis3.Value;
        if (Axis4.HasValue && axisMapping.TryGetValue(4, out var n4)) dict[n4] = Axis4.Value;
        if (Axis5.HasValue && axisMapping.TryGetValue(5, out var n5)) dict[n5] = Axis5.Value;
        if (Axis6.HasValue && axisMapping.TryGetValue(6, out var n6)) dict[n6] = Axis6.Value;
        return dict;
    }
}

