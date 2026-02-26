using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanOpenDiagView : UserControl
{
    private readonly DispatcherTimer _refreshTimer;

    public CanOpenDiagView()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel { RawFrameMonitor: var vm })
                vm.Flush();
        };
        _refreshTimer.Start();
    }

    private void QuickRead_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split(':');
        if (parts.Length != 2) return;

        if (DataContext is not MainViewModel mainVm) return;
        var vm = mainVm.CanOpenDiag;
        vm.SdoIndex = parts[0];
        vm.SdoSub   = parts[1];
        vm.SdoReadCommand.Execute(null);
    }
}
