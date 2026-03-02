using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class MainViewModel : ObservableObject
{
    public ConnectionViewModel      Connection      { get; }
    public RawFrameMonitorViewModel RawFrameMonitor { get; }
    public CanOpenDiagViewModel     CanOpenDiag     { get; }
    public MotorControlViewModel    MotorControl    { get; }
    public ParameterViewModel       Parameter       { get; }
    public TrendChartViewModel      TrendChart      { get; }
    public TestSequenceViewModel    TestSequence    { get; }
    public ModbusViewModel          Modbus          { get; }
    public PowerCycleViewModel      PowerCycle      { get; }

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        MotorControlViewModel motorControl,
        ParameterViewModel parameter,
        TrendChartViewModel trendChart,
        TestSequenceViewModel testSequence,
        ModbusViewModel modbus,
        PowerCycleViewModel powerCycle)
    {
        Connection      = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag     = canOpenDiag;
        MotorControl    = motorControl;
        Parameter       = parameter;
        TrendChart      = trendChart;
        TestSequence    = testSequence;
        Modbus          = modbus;
        PowerCycle      = powerCycle;

        CanOpenDiag.ActiveNodeIdChanged += OnActiveNodeIdChanged;
    }

    private void OnActiveNodeIdChanged(byte nodeId)
    {
        MotorControl.SetNodeId(nodeId);
        Parameter.SetNodeId(nodeId);
        TrendChart.SetNodeId(nodeId);
        TestSequence.SetNodeId(nodeId);
    }
}
