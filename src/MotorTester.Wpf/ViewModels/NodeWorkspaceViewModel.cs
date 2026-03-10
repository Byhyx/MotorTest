using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;
  
public partial class NodeWorkspaceViewModel : ObservableObject, IDisposable
{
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
        TrendChart.Dispose();
        TestSequence.Dispose();
        Modbus.Dispose();
        PowerCycle.Dispose();
        MotorControl.Dispose();
    }
}
