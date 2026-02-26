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
    }
}
