using CommunityToolkit.Mvvm.ComponentModel;

namespace MotorTester.Wpf.ViewModels;

public partial class NodeWorkspaceViewModel : ObservableObject, IDisposable
{
    public byte NodeId { get; }
    public string Header => $"节点 0x{NodeId:X2}";

    [ObservableProperty] private bool _isOnline = true;
    [ObservableProperty] private int _selectedTabIndex;

    private const int ParameterTabIndex = 4;

    partial void OnSelectedTabIndexChanged(int value)
    {
        // 切换到“参数管理”页签时自动读取一次全部参数
        if (value == ParameterTabIndex)
            Parameter.ReadAllCommand.Execute(null);
    }

    public MotorControlViewModel MotorControl { get; }
    public ParameterViewModel Parameter { get; }
    public TrendChartViewModel TrendChart { get; }
    public TestSequenceViewModel TestSequence { get; }
    public StallTestViewModel StallTest { get; }
    public ModbusViewModel Modbus { get; }
    public event Action<NodeWorkspaceViewModel, bool>? SdoMonitorSuppressRequested;

    public NodeWorkspaceViewModel(
        byte nodeId,
        MotorControlViewModel motorControl,
        ParameterViewModel parameter,
        TrendChartViewModel trendChart,
        TestSequenceViewModel testSequence,
        StallTestViewModel stallTest,
        ModbusViewModel modbus)
    {
        NodeId = nodeId;
        MotorControl = motorControl;
        Parameter = parameter;
        TrendChart = trendChart;
        TestSequence = testSequence;
        StallTest = stallTest;
        Modbus = modbus;

        TrendChart.SuppressSdoMonitorOptionChanged += OnSuppressSdoMonitorOptionChanged;
    }

    public void SaveMileage() => TrendChart.SaveMileage();

    public async Task StopAllTasksAsync()
    {
        await Task.WhenAll(
            TestSequence.StopAsync(),
            MotorControl.StopAllCyclesAsync(),
            StallTest.StopAsync()
        );
    }

    public void Dispose()
    {
        TrendChart.SuppressSdoMonitorOptionChanged -= OnSuppressSdoMonitorOptionChanged;
        TrendChart.Dispose();
        TestSequence.Dispose();
        StallTest.Dispose();
        Modbus.Dispose();
        MotorControl.Dispose();
    }

    private void OnSuppressSdoMonitorOptionChanged(bool suppress)
    {
        SdoMonitorSuppressRequested?.Invoke(this, suppress);
    }
}

