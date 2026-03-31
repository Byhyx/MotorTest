using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;
  
public partial class NodeWorkspaceViewModel : ObservableObject, IDisposable
{
    private bool _trendIsActive;
    private bool _trendIsRecording;
    private bool _sdoMonitorSuppressedByTrendRecording;

    public byte NodeId { get; }
    public string Header => $"节点 0x{NodeId:X2}";

    [ObservableProperty] private bool _isOnline = true;

    public MotorControlViewModel MotorControl { get; }
    public ParameterViewModel Parameter { get; }
    public TrendChartViewModel TrendChart { get; }
    public TestSequenceViewModel TestSequence { get; }
    public ModbusViewModel Modbus { get; }
    public PowerCycleViewModel PowerCycle { get; }

    public NodeWorkspaceViewModel(
        byte nodeId,
        MotorControlViewModel motorControl,
        ParameterViewModel parameter,
        TrendChartViewModel trendChart,
        TestSequenceViewModel testSequence,
        ModbusViewModel modbus,
        PowerCycleViewModel powerCycle)
    {
        NodeId = nodeId;
        MotorControl = motorControl;
        Parameter = parameter;
        TrendChart = trendChart;
        TestSequence = testSequence;
        Modbus = modbus;
        PowerCycle = powerCycle;

        _trendIsActive = TrendChart.IsUiActive;
        _trendIsRecording = TrendChart.IsRecording;
        TrendChart.UiActiveChanged += OnTrendUiActiveChanged;
        TrendChart.RecordingStateChanged += OnTrendRecordingStateChanged;
        ApplyTrendSdoPolicy();
    }

    public void SaveMileage() => TrendChart.SaveMileage();

    public async Task StopAllTasksAsync()
    {
        await Task.WhenAll(
            TestSequence.StopAsync(),
            PowerCycle.StopAsync(),
            MotorControl.StopAllCyclesAsync()
        );
    }

    public void Dispose()
    {
        TrendChart.UiActiveChanged -= OnTrendUiActiveChanged;
        TrendChart.RecordingStateChanged -= OnTrendRecordingStateChanged;
        TrendChart.Dispose();
        TestSequence.Dispose();
        Modbus.Dispose();
        PowerCycle.Dispose();
        MotorControl.Dispose();
    }

    private void OnTrendUiActiveChanged(bool isActive)
    {
        _trendIsActive = isActive;
        ApplyTrendSdoPolicy();
    }

    private void OnTrendRecordingStateChanged(bool isRecording)
    {
        _trendIsRecording = isRecording;
        ApplyTrendSdoPolicy();
    }

    // Policy:
    // 1) start recording => pause SDO realtime monitor immediately.
    // 2) reopen SDO monitor only when recording has stopped and trend page is no longer active.
    private void ApplyTrendSdoPolicy()
    {
        if (_trendIsRecording)
        {
            _sdoMonitorSuppressedByTrendRecording = true;
            MotorControl.SetSdoRealtimeMonitorEnabled(false);
            return;
        }

        if (!_trendIsActive && _sdoMonitorSuppressedByTrendRecording)
        {
            _sdoMonitorSuppressedByTrendRecording = false;
            MotorControl.SetSdoRealtimeMonitorEnabled(true);
        }
    }
}
