using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MotorTester.Wpf.ViewModels;

public class TestMonitorItem : ObservableObject
{
    private readonly NodeWorkspaceViewModel _ws;

    public NodeWorkspaceViewModel Workspace => _ws;
    public byte NodeId => _ws.NodeId;
    public string NodeHeader => _ws.Header;

    private bool _isOnline;
    private string _testType = "-";
    private string _motorStateText = "";
    private string _alarmCodeText = "";
    private string _testStateText = "停止";
    private bool _isRunning;
    private bool _isDurabilityRunning;
    private bool _isStallRunning;
    private string _recordFilePath = "";
    private string _elapsedText = "";

    public bool IsOnline { get => _isOnline; set => SetProperty(ref _isOnline, value); }
    public string TestType { get => _testType; set => SetProperty(ref _testType, value); }
    public string MotorStateText { get => _motorStateText; set => SetProperty(ref _motorStateText, value); }
    public string AlarmCodeText { get => _alarmCodeText; set => SetProperty(ref _alarmCodeText, value); }
    public string TestStateText { get => _testStateText; set => SetProperty(ref _testStateText, value); }
    public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }
    public bool IsDurabilityRunning { get => _isDurabilityRunning; set => SetProperty(ref _isDurabilityRunning, value); }
    public bool IsStallRunning { get => _isStallRunning; set => SetProperty(ref _isStallRunning, value); }
    public string RecordFilePath { get => _recordFilePath; set => SetProperty(ref _recordFilePath, value); }
    public string ElapsedText { get => _elapsedText; set => SetProperty(ref _elapsedText, value); }

    public ICommand StartDurabilityCommand { get; }
    public ICommand StartStallCommand { get; }
    public ICommand StopCommand { get; }

    public TestMonitorItem(NodeWorkspaceViewModel ws)
    {
        _ws = ws;
        StartDurabilityCommand = ws.TestSequence.StartTestCommand;
        StartStallCommand = ws.StallTest.StartTestCommand;
        StopCommand = new RelayCommand(StopTest, () => IsRunning);
        Refresh();
    }

    private void StopTest()
    {
        if (_ws.TestSequence.IsRunning)
            _ws.TestSequence.StopTestCommand.Execute(null);
        if (_ws.StallTest.IsRunning)
            _ws.StallTest.StopTestCommand.Execute(null);
    }

    private static string FormatAlarmCode(string? code, string? desc)
    {
        if (string.IsNullOrEmpty(code) || code == "无")
            return "无";
        return string.IsNullOrEmpty(desc) ? code : $"{code}（{desc}）";
    }

    public void Refresh()
    {
        IsOnline = _ws.IsOnline;
        MotorStateText = _ws.MotorControl.StateText;
        AlarmCodeText = FormatAlarmCode(_ws.MotorControl.AlarmCodeText, _ws.MotorControl.AlarmCodeDesc);
        var isDurabilityRunning = _ws.TestSequence.IsRunning;
        var isStallRunning = _ws.StallTest.IsRunning;
        IsDurabilityRunning = isDurabilityRunning;
        IsStallRunning = isStallRunning;
        IsRunning = isDurabilityRunning || isStallRunning;

        if (isDurabilityRunning)
        {
            TestType = "耐久";
            TestStateText = _ws.TestSequence.StateText;
            var totalS = _ws.TestSequence.TotalElapsedS;
            var ts = TimeSpan.FromSeconds(totalS);
            ElapsedText = ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }
        else if (isStallRunning)
        {
            TestType = "堵转";
            TestStateText = _ws.StallTest.StateText;
            ElapsedText = $"{_ws.StallTest.CurrentCycle} / {_ws.StallTest.CycleCount}";
        }
        else
        {
            TestType = "-";
            TestStateText = "停止";
            ElapsedText = "";
        }

        RecordFilePath = _ws.TestSequence.RecordFilePath ?? "";
        ((RelayCommand)StopCommand).NotifyCanExecuteChanged();
    }
}

public partial class TestMonitorViewModel : ObservableObject
{
    private readonly INodeWorkspaceManager _workspaceManager;

    public ObservableCollection<TestMonitorItem> Items { get; } = [];

    public TestMonitorViewModel(INodeWorkspaceManager workspaceManager)
    {
        _workspaceManager = workspaceManager;
    }

    public void RefreshAll()
    {
        SyncItems();
        foreach (var item in Items)
            item.Refresh();
    }

    private void SyncItems()
    {
        var workspaceIds = new HashSet<byte>();
        foreach (var ws in _workspaceManager.Workspaces)
        {
            workspaceIds.Add(ws.NodeId);
            if (Items.All(i => i.NodeId != ws.NodeId))
                Items.Add(new TestMonitorItem(ws));
        }

        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!workspaceIds.Contains(Items[i].NodeId))
                Items.RemoveAt(i);
        }

        // Sort by NodeId for consistent display order
        var sorted = Items.OrderBy(x => x.NodeId).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            var currentIdx = Items.IndexOf(sorted[i]);
            if (currentIdx != i)
                Items.Move(currentIdx, i);
        }
    }
}
