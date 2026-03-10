using System.Collections.ObjectModel;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Mileage;
using MotorTester.Core.Parameters;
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
        INmtService nmt)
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
            return workspace;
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
        var motorControl = new MotorControlViewModel(_factory, _dispatcher, _broker, _settings, _nmt);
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
            _broker);
        var powerCycle = new PowerCycleViewModel(
            _factory,
            _router,
            new ModbusRtuClient(),
            _dispatcher,
            _broker,
            _canBus,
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
