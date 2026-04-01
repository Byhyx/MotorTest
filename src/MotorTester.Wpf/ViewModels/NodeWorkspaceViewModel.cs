using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;
  
public partial class NodeWorkspaceViewModel : ObservableObject, IDisposable
{
    private bool _suppressSdoMonitorDuringRecording;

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

        _suppressSdoMonitorDuringRecording = TrendChart.SuppressSdoMonitorDuringRecording;
        TrendChart.SuppressSdoMonitorOptionChanged += OnSuppressSdoMonitorOptionChanged;
        ApplySdoMonitorMask();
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
        TrendChart.SuppressSdoMonitorOptionChanged -= OnSuppressSdoMonitorOptionChanged;
        TrendChart.Dispose();
        TestSequence.Dispose();
        Modbus.Dispose();
        PowerCycle.Dispose();
        MotorControl.Dispose();
    }

    private void OnSuppressSdoMonitorOptionChanged(bool suppress)
    {
        _suppressSdoMonitorDuringRecording = suppress;
        ApplySdoMonitorMask();
    }

    // Manual policy: checkbox directly controls whether SDO monitor is masked.
    private void ApplySdoMonitorMask()
    {
        MotorControl.SetSdoRealtimeMonitorEnabled(!_suppressSdoMonitorDuringRecording);
    }
}

