using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class CanOpenDiagView : UserControl
{
    private readonly DispatcherTimer _refreshTimer;
    private BatchSendWindow? _batchSendWindow;
    private DateTime _lastRawFrameAutoScrollAtUtc = DateTime.MinValue;
    private DateTime _lastModbusFrameAutoScrollAtUtc = DateTime.MinValue;

    public CanOpenDiagView()
    {
        InitializeComponent();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _refreshTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel mvm)
            {
                mvm.RawFrameMonitor.Flush();
                mvm.ModbusFrameMonitor.Flush();

                // CANopen auto-scroll
                var canVm = mvm.RawFrameMonitor;
                if (canVm.AutoScroll && canVm.Frames.Count > 0)
                {
                    var nowUtc = DateTime.UtcNow;
                    if ((nowUtc - _lastRawFrameAutoScrollAtUtc).TotalMilliseconds >= 180)
                    {
                        RawFrameDataGrid.ScrollIntoView(canVm.Frames[^1]);
                        _lastRawFrameAutoScrollAtUtc = nowUtc;
                    }
                }

                // Modbus auto-scroll
                var modbusVm = mvm.ModbusFrameMonitor;
                if (modbusVm.AutoScroll && modbusVm.Frames.Count > 0)
                {
                    var nowUtc2 = DateTime.UtcNow;
                    if ((nowUtc2 - _lastModbusFrameAutoScrollAtUtc).TotalMilliseconds >= 180)
                    {
                        ModbusFrameDataGrid.ScrollIntoView(modbusVm.Frames[^1]);
                        _lastModbusFrameAutoScrollAtUtc = nowUtc2;
                    }
                }
            }
        };
        _refreshTimer.Start();

        Loaded   += (_, _) => SubscribeEvents();
        Unloaded += (_, _) => UnsubscribeEvents();
    }

    private CanOpenDiagViewModel? DiagVm =>
        (DataContext as MainViewModel)?.CanOpenDiag;

    private RawFrameMonitorViewModel? RawFrameVm =>
        (DataContext as MainViewModel)?.RawFrameMonitor;

    private void SubscribeEvents()
    {
        if (RawFrameVm is { } vm2)
        {
            vm2.SaveFileDialogRequested -= OnSaveFileDialogRequested;
            vm2.SaveFileDialogRequested += OnSaveFileDialogRequested;
            vm2.FilterConfigRequested -= OnFilterConfigRequested;
            vm2.FilterConfigRequested += OnFilterConfigRequested;
            vm2.FrameTrendRequested -= OnFrameTrendRequested;
            vm2.FrameTrendRequested += OnFrameTrendRequested;
            vm2.BatchSendRequested -= OnBatchSendRequested;
            vm2.BatchSendRequested += OnBatchSendRequested;
        }
    }

    private void UnsubscribeEvents()
    {
        if (RawFrameVm is { } vm2)
        {
            vm2.SaveFileDialogRequested -= OnSaveFileDialogRequested;
            vm2.FilterConfigRequested -= OnFilterConfigRequested;
            vm2.FrameTrendRequested -= OnFrameTrendRequested;
            vm2.BatchSendRequested -= OnBatchSendRequested;
        }
    }

    private void OnSaveFileDialogRequested()
    {
        var dlg = new SaveFileDialog
        {
            Title = "选择保存文件",
            Filter = "CSV文件|*.csv",
            FileName = $"raw_frames_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };
        if (dlg.ShowDialog() == true)
            RawFrameVm?.SetSaveFilePath(dlg.FileName);
        else
            RawFrameVm?.SetSaveFilePath(null);
    }

    private void OnFilterConfigRequested()
    {
        if (RawFrameVm == null) return;
        var vm = new FilterConfigViewModel(RawFrameVm.FilterRanges, RawFrameVm.FilterEnabled);
        var window = new FilterConfigWindow(vm) { Owner = System.Windows.Window.GetWindow(this) };
        if (window.ShowDialog() == true)
        {
            RawFrameVm.FilterEnabled = vm.GetResultFilterEnabled();
        }
    }

    private void OnFrameTrendRequested()
    {
        if (DataContext is not MainViewModel) return;
        var canBus = ((App)App.Current).Services.GetRequiredService<MotorTester.Core.Abstractions.ICanBus>();
        var vm = new FrameTrendViewModel(canBus);
        var window = new FrameTrendWindow { DataContext = vm, Owner = System.Windows.Window.GetWindow(this) };
        window.Show();
    }

    private void OnBatchSendRequested()
    {
        if (_batchSendWindow is { IsLoaded: true })
        {
            _batchSendWindow.Activate();
            return;
        }

        var canBus = ((App)App.Current).Services.GetRequiredService<MotorTester.Core.Abstractions.ICanBus>();
        var trafficGate = ((App)App.Current).Services.GetRequiredService<MotorTester.Core.Abstractions.ICanTrafficGate>();
        var vm = new BatchSendViewModel(canBus, trafficGate);
        _batchSendWindow = new BatchSendWindow(vm) { Owner = System.Windows.Window.GetWindow(this) };
        _batchSendWindow.Closed += (_, _) => _batchSendWindow = null;
        _batchSendWindow.Show();
    }

    private void RecordAllZero_Click(object sender, RoutedEventArgs e)
    {
        var services = ((App)Application.Current).Services;
        var vm = new ZeroAllViewModel(
            services.GetRequiredService<MotorTester.Wpf.ViewModels.INodeWorkspaceManager>(),
            services.GetRequiredService<MotorTester.Core.Abstractions.IMotorControllerFactory>(),
            services.GetRequiredService<MotorTester.Wpf.Concurrency.INodeCommandBroker>());
        var window = new ZeroAllWindow
        {
            DataContext = vm,
            Owner = Window.GetWindow(this)
        };
        window.ShowDialog();
    }

    private void NodeStates_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && grid.SelectedItem is NodeStateItem item)
        {
            DiagVm?.ActivateSingleMotorCommand.Execute(item.NodeId);
            if (DataContext is MainViewModel mainVm)
            {
                var option = mainVm.NodeOptions.FirstOrDefault(o => o.NodeId == item.NodeId);
                if (option is not null)
                    mainVm.SelectedNodeOption = option;
                mainVm.SwitchViewCommand.Execute(ViewType.NodeWorkspace);
            }
        }
    }

    private void Button_Click(object sender, RoutedEventArgs e)
    {

    }

    private void Button_Click_1(object sender, RoutedEventArgs e)
    {

    }
}
