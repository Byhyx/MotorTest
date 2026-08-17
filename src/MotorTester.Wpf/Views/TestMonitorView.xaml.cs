using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MotorTester.Wpf;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class TestMonitorView : UserControl
{
    private DispatcherTimer? _refreshTimer;

    public TestMonitorView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel mvm) return;
        var vm = mvm.TestMonitor;

        vm.RefreshAll();

        _refreshTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(500),
            DispatcherPriority.Normal,
            (_, _) => vm.RefreshAll(),
            Dispatcher);
        _refreshTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _refreshTimer?.Stop();
        _refreshTimer = null;
    }

    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not TestMonitorItem item)
            return;
        if (DataContext is not MainViewModel mvm)
            return;

        var ws = item.Workspace;

        // 切换到工作区视图
        mvm.CurrentView = ViewType.NodeWorkspace;

        // 选中目标节点
        var option = mvm.NodeOptions.FirstOrDefault(n => n.NodeId == item.NodeId);
        if (option is not null)
            mvm.SelectedNodeOption = option;

        // 根据测试类型跳转到对应 Tab
        ws.SelectedTabIndex = item.IsDurabilityRunning ? 1
            : item.IsStallRunning ? 2
            : 0;
    }
}
