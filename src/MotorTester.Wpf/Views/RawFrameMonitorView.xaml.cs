using System.Windows.Controls;
using System.Windows.Threading;

namespace MotorTester.Wpf.Views;

public partial class RawFrameMonitorView : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public RawFrameMonitorView()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (DataContext is ViewModels.RawFrameMonitorViewModel vm)
                vm.Flush();
        };
        _refreshTimer.Start();
    }
}
