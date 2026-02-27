using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class MainViewModel : ObservableObject
{
    public ConnectionViewModel      Connection    { get; }
    public RawFrameMonitorViewModel RawFrameMonitor { get; }
    public CanOpenDiagViewModel     CanOpenDiag   { get; }
    public MotorControlViewModel    MotorControl  { get; }
    public ParameterViewModel       Parameter     { get; }
    public TrendChartViewModel      TrendChart    { get; }
    public TestSequenceViewModel    TestSequence  { get; }

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        MotorControlViewModel motorControl,
        ParameterViewModel parameter,
        TrendChartViewModel trendChart,
        TestSequenceViewModel testSequence)
    {
        Connection      = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag     = canOpenDiag;
        MotorControl    = motorControl;
        Parameter       = parameter;
        TrendChart      = trendChart;
        TestSequence    = testSequence;

        // CANopen 诊断 NMT 节点 ID 变化时，同步到所有其他 Tab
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
