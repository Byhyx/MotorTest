using System.Collections.ObjectModel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Mileage;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure.Modbus;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

public sealed class NodeWorkspaceManager : INodeWorkspaceManager
{
    private readonly IMotorControllerFactory _factory;
    private readonly ICanOpenRouter _router;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;
    private readonly ParameterService _parameterService;
    private readonly MileageRepository _mileageRepository;
    private readonly INodeCommandBroker _broker;
    private readonly ICanBus _canBus;
    private readonly ITpdoConfigurator _tpdoConfig;
    private readonly IRpdoConfigurator _rpdoConfig;
    private readonly ISdoClient _sdo;
    private readonly INmtService _nmt;
    private readonly ProtocolTimings _timings;

    private readonly object _syncRoot = new();

    public ObservableCollection<NodeWorkspaceViewModel> Workspaces { get; } = [];

    public NodeWorkspaceManager(
        IMotorControllerFactory factory,
        ICanOpenRouter router,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ParameterService parameterService,
        MileageRepository mileageRepository,
        INodeCommandBroker broker,
        ICanBus canBus,
        ITpdoConfigurator tpdoConfig,
        IRpdoConfigurator rpdoConfig,
        ISdoClient sdo,
        INmtService nmt,
        ProtocolTimings timings)
    {
        _factory = factory;
        _router = router;
        _settings = settings;
        _dispatcher = dispatcher;
        _parameterService = parameterService;
        _mileageRepository = mileageRepository;
        _broker = broker;
        _canBus = canBus;
        _tpdoConfig = tpdoConfig;
        _rpdoConfig = rpdoConfig;
        _sdo = sdo;
        _nmt = nmt;
        _timings = timings;
    }

    public NodeWorkspaceViewModel GetOrAdd(byte nodeId)
    {
        lock (_syncRoot)
        {
            var existing = Workspaces.FirstOrDefault(w => w.NodeId == nodeId);
            if (existing is not null)
                return existing;

            var workspace = Create(nodeId);
            Workspaces.Add(workspace);
            _ = ConfigurePdoAsync(workspace);
            return workspace;
        }
    }

    private async Task ConfigurePdoAsync(NodeWorkspaceViewModel workspace)
    {
        const int timeoutMs = 10000;
        const int pollIntervalMs = 500;
        const int maxRetries = 3;

        // 等待节点进入 PreOperational 或 Operational 状态（最多 10 秒）
        int elapsed = 0;
        while (elapsed < timeoutMs)
        {
            var state = _nmt.GetNodeState(workspace.NodeId);
            if (state is NmtState.PreOperational or NmtState.Operational)
                break;
            await Task.Delay(pollIntervalMs);
            elapsed += pollIntervalMs;
        }

        if (elapsed >= timeoutMs)
        {
            System.Diagnostics.Debug.WriteLine($"[PDO配置] 节点 0x{workspace.NodeId:X2} 等待状态超时");
            return;
        }

        // 重试配置 PDO（最多 3 次）
        // 注意：AutoConfigureTpdoAsync 内部会记录日志，但不返回成功/失败状态
        // 因此这里只是简单重试，无法根据结果提前退出
        for (int retry = 0; retry < maxRetries; retry++)
        {
            if (retry > 0)
            {
                System.Diagnostics.Debug.WriteLine($"[PDO配置] 节点 0x{workspace.NodeId:X2} 重试第 {retry} 次");
                await Task.Delay(1000);
            }

            try
            {
                await workspace.MotorControl.AutoConfigureTpdoAsync();
                break; // 如果没有异常，认为配置成功
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PDO配置] 节点 0x{workspace.NodeId:X2} 配置失败: {ex.Message}");
                if (retry == maxRetries - 1)
                {
                    System.Diagnostics.Debug.WriteLine($"[PDO配置] 节点 0x{workspace.NodeId:X2} 达到最大重试次数");
                }
            }
        }
    }

    public bool TryGet(byte nodeId, out NodeWorkspaceViewModel workspace)
    {
        lock (_syncRoot)
        {
            var found = Workspaces.FirstOrDefault(w => w.NodeId == nodeId);
            if (found is not null)
            {
                workspace = found;
                return true;
            }

            workspace = null!;
            return false;
        }
    }

    public void SaveAllMileage()
    {
        lock (_syncRoot)
        {
            foreach (var w in Workspaces)
                w.SaveMileage();
        }
    }

    public void SetNodeOnlineStatus(byte nodeId, bool isOnline)
    {
        if (TryGet(nodeId, out var workspace))
            workspace.IsOnline = isOnline;
    }

    public async Task StopNodeAsync(byte nodeId)
    {
        if (TryGet(nodeId, out var workspace))
        {
            await workspace.StopAllTasksAsync();
            _broker.ForceReleaseAll(nodeId);
        }
    }

    public async Task StopAllAsync()
    {
        var tasks = new List<Task>();
        lock (_syncRoot)
        {
            foreach (var w in Workspaces)
            {
                tasks.Add(w.StopAllTasksAsync());
                _broker.ForceReleaseAll(w.NodeId);
            }
        }
        await Task.WhenAll(tasks);
    }

    private NodeWorkspaceViewModel Create(byte nodeId)
    {
        var motorControl = new MotorControlViewModel(_factory, _dispatcher, _broker, _settings, _nmt, _timings);
        var parameter    = new ParameterViewModel(_parameterService, _dispatcher, _broker, _factory, _tpdoConfig, _rpdoConfig, _sdo, _nmt);
        var trend        = new TrendChartViewModel(_factory, _settings, _dispatcher, _mileageRepository);

        var modbusClient = new ModbusRtuClient();
        var modbusVm = new ModbusViewModel(modbusClient, _dispatcher, _settings);
        var testSequence = new TestSequenceViewModel(
            _factory,
            _settings,
            _dispatcher,
            modbusClient,
            modbusVm,
            _broker,
            _timings);
        var powerCycle = new PowerCycleViewModel(
            _factory,
            _router,
            new ModbusRtuClient(),
            _dispatcher,
            _broker,
            _canBus,
            _sdo,
            _settings);

        motorControl.SetNodeId(nodeId);
        parameter.SetNodeId(nodeId);
        trend.SetNodeId(nodeId);
        testSequence.SetNodeId(nodeId);
        powerCycle.NodeIdInput = nodeId.ToString();

        return new NodeWorkspaceViewModel(
            nodeId,
            motorControl,
            parameter,
            trend,
            testSequence,
            modbusVm,
            powerCycle);
    }
}
