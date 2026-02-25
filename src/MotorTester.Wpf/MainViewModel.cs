using CommunityToolkit.Mvvm.ComponentModel;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf;

public partial class MainViewModel : ObservableObject
{
    public ConnectionViewModel      Connection    { get; }
    public RawFrameMonitorViewModel RawFrameMonitor { get; }
    public CanOpenDiagViewModel     CanOpenDiag   { get; }
    public MotorControlViewModel    MotorControl  { get; }

    public MainViewModel(
        ConnectionViewModel connection,
        RawFrameMonitorViewModel rawFrameMonitor,
        CanOpenDiagViewModel canOpenDiag,
        MotorControlViewModel motorControl)
    {
        Connection      = connection;
        RawFrameMonitor = rawFrameMonitor;
        CanOpenDiag     = canOpenDiag;
        MotorControl    = motorControl;
    }
}
