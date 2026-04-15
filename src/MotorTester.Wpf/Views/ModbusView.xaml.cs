using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class ModbusView : UserControl
{
    private readonly Dictionary<int, DynamometerCalibrationMonitorWindow> _calibrationWindows = [];
    private ModbusViewModel? _boundVm;

    public ModbusView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachVm(DataContext as ModbusViewModel);
        _boundVm?.ReloadFromSettings();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        AttachVm(null);
        foreach (var window in _calibrationWindows.Values.ToList())
            window.Close();
        _calibrationWindows.Clear();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachVm(e.NewValue as ModbusViewModel);
        if (IsLoaded)
            _boundVm?.ReloadFromSettings();
    }

    private void AttachVm(ModbusViewModel? vm)
    {
        if (ReferenceEquals(_boundVm, vm))
            return;

        if (_boundVm is not null)
        {
            _boundVm.DynamometerCalibrationStarted -= OnCalibrationStarted;
            _boundVm.DynamometerCalibrationStepCaptured -= OnCalibrationStepCaptured;
            _boundVm.DynamometerCalibrationCompleted -= OnCalibrationCompleted;
        }

        _boundVm = vm;

        if (_boundVm is not null)
        {
            _boundVm.DynamometerCalibrationStarted += OnCalibrationStarted;
            _boundVm.DynamometerCalibrationStepCaptured += OnCalibrationStepCaptured;
            _boundVm.DynamometerCalibrationCompleted += OnCalibrationCompleted;
        }
    }

    private void OnCalibrationStarted(DynamometerCalibrationSessionStarted session)
    {
        Dispatcher.Invoke(() =>
        {
            var viewModel = new DynamometerCalibrationMonitorViewModel(session);
            var window = new DynamometerCalibrationMonitorWindow(viewModel)
            {
                Owner = Window.GetWindow(this)
            };
            window.Closed += (_, _) =>
            {
                _calibrationWindows.Remove(session.SessionId);
                _boundVm?.CancelDynamometerCalibration();
            };
            _calibrationWindows[session.SessionId] = window;
            window.Show();
            window.Activate();
        });
    }

    private void OnCalibrationStepCaptured(DynamometerCalibrationStepSample sample)
    {
        Dispatcher.Invoke(() =>
        {
            if (_calibrationWindows.TryGetValue(sample.SessionId, out var window)
                && window.DataContext is DynamometerCalibrationMonitorViewModel vm)
            {
                vm.AddStep(sample);
            }
        });
    }

    private void OnCalibrationCompleted(DynamometerCalibrationSessionCompleted completed)
    {
        Dispatcher.Invoke(() =>
        {
            if (_calibrationWindows.TryGetValue(completed.SessionId, out var window)
                && window.DataContext is DynamometerCalibrationMonitorViewModel vm)
            {
                vm.Complete(completed);
                window.Activate();
            }
        });
    }

    private void BrowseDynamometerRangeTable_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ModbusViewModel vm)
            return;

        var dlg = new OpenFileDialog
        {
            Title = "Select Dynamometer Range Table",
            Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
            vm.LoadDynamometerRangeTableCommand.Execute(dlg.FileName);
    }

    private void OperationResultTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox tb) return;
        if (_boundVm?.IsOperationResultAutoScroll != true) return;
        tb.ScrollToEnd();
    }

    private void OperationResultTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_boundVm is null) return;
        _boundVm.IsOperationResultAutoScroll = false;
    }
}
