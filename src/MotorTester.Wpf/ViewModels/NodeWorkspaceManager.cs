using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Mileage;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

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
    private readonly ISdoSnapshotStore _sdoSnapshotStore;
    private readonly ISdoTelemetryService _sdoTelemetryService;
    private readonly INmtService _nmt;
    private readonly IModbusClient _modbus;
    private readonly ITorqueSensorReader _torqueSensorReader;
    private readonly ITorqueTelemetryCache _torqueTelemetryCache;
    private readonly ProtocolTimings _timings;
    private readonly ILogger<NodeWorkspaceManager> _logger;

    private readonly object _syncRoot = new();
    private bool _suppressSdoMonitorForOnlineNodes;
    private bool _syncingSdoMonitorSuppressOption;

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
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetryService,
        INmtService nmt,
        IModbusClient modbus,
        ITorqueSensorReader torqueSensorReader,
        ITorqueTelemetryCache torqueTelemetryCache,
        ProtocolTimings timings,
        ILogger<NodeWorkspaceManager> logger)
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
        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetryService = sdoTelemetryService;
        _nmt = nmt;
        _modbus = modbus;
        _torqueSensorReader = torqueSensorReader;
        _torqueTelemetryCache = torqueTelemetryCache;
        _timings = timings;
        _logger = logger;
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
            ApplySdoMonitorMask(workspace);
            if (nodeId > 0 && _settings.Current.Protocol.AutoConfigureTpdo)
                _ = ConfigurePdoAsync(workspace);
            return workspace;
        }
    }

    private async Task ConfigurePdoAsync(NodeWorkspaceViewModel workspace)
    {
        const int timeoutMs = 10000;
        const int pollIntervalMs = 500;
        const int maxRetries = 3;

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
            _logger.LogWarning("PDO配置超时 NodeId=0x{NodeId:X2} 等待状态超时", workspace.NodeId);
            return;
        }

        for (int retry = 0; retry < maxRetries; retry++)
        {
            if (retry > 0)
            {
                _logger.LogDebug("PDO配置重试 NodeId=0x{NodeId:X2} 第{Retry}次", workspace.NodeId, retry);
                await Task.Delay(1000);
            }

            try
            {
                await workspace.MotorControl.AutoConfigureTpdoAsync();
                _logger.LogInformation("PDO配置成功 NodeId=0x{NodeId:X2}", workspace.NodeId);
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDO配置失败 NodeId=0x{NodeId:X2} 重试={Retry}/{MaxRetries}",
                    workspace.NodeId, retry + 1, maxRetries);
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
        {
            workspace.IsOnline = isOnline;
            ApplySdoMonitorMask(workspace);
        }
    }

    public async Task StopNodeAsync(byte nodeId)
    {
        if (TryGet(nodeId, out var workspace))
        {
            await workspace.StopAllTasksAsync();
            _broker.ForceReleaseAll(nodeId);
        }

        await WriteControlWordAfterStopAsync(nodeId);
    }

    public async Task StopAllAsync()
    {
        var tasks = new List<Task>();
        var nodeIds = new List<byte>();
        lock (_syncRoot)
        {
            foreach (var w in Workspaces)
            {
                tasks.Add(w.StopAllTasksAsync());
                _broker.ForceReleaseAll(w.NodeId);
                nodeIds.Add(w.NodeId);
            }
        }
        await Task.WhenAll(tasks);

        foreach (var nodeId in nodeIds)
            await WriteControlWordAfterStopAsync(nodeId);
    }

    private async Task WriteControlWordAfterStopAsync(byte nodeId)
    {
        if (nodeId == 0) return;

        try
        {
            var options = new SdoRequestOptions(
                Priority: SdoPriority.Critical,
                Owner: "NodeWorkspaceManager.StopControlWord");
            var result = await _sdo.WriteAsync(
                nodeId,
                Cia402ObjectDictionary.ControlWord,
                BitConverter.GetBytes((ushort)0x0002),
                options);

            if (!result.Success)
            {
                _logger.LogWarning(
                    "Stop flow: failed to write control word 0x0002 to node 0x{NodeId:X2}, abort=0x{AbortCode:X8}",
                    nodeId,
                    (uint)result.AbortCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Stop flow: exception while writing control word 0x0002 to node 0x{NodeId:X2}",
                nodeId);
        }
    }

    private NodeWorkspaceViewModel Create(byte nodeId)
    {
        var torqueSensorMonitor = new TorqueSensorRealtimeMonitor(
            _torqueSensorReader,
            _modbus,
            _dispatcher,
            _torqueTelemetryCache,
            _timings);
        var modbusVm = new ModbusViewModel(_modbus, _torqueSensorReader, _dispatcher, torqueSensorMonitor);
        modbusVm.SetNodeId(nodeId, _settings.Current.Peripheral);
        var motorControl = new MotorControlViewModel(_factory, _dispatcher, _broker, _sdo, _sdoSnapshotStore, _sdoTelemetryService, _settings, _nmt, _timings, torqueSensorMonitor);
        var parameter    = new ParameterViewModel(_parameterService, _dispatcher, _broker, _factory, _tpdoConfig, _rpdoConfig, _sdo, _nmt, modbusVm);
        var trend        = new TrendChartViewModel(_factory, _settings, _dispatcher, _mileageRepository, motorControl, parameter);

        var testSequence = new TestSequenceViewModel(
            _factory,
            _settings,
            _dispatcher,
            _router,
            _canBus,
            _sdoSnapshotStore,
            _sdoTelemetryService,
            _modbus,
            _torqueSensorReader,
            _torqueTelemetryCache,
            modbusVm,
            _broker,
            _timings,
            _sdo);

        var stallTest = new StallTestViewModel(
            _factory,
            _dispatcher,
            _broker,
            _settings,
            _sdoSnapshotStore);

        motorControl.SetNodeId(nodeId);
        parameter.SetNodeId(nodeId);
        trend.SetNodeId(nodeId);
        testSequence.SetNodeId(nodeId);
        stallTest.SetNodeId(nodeId);

        var workspace = new NodeWorkspaceViewModel(
            nodeId,
            motorControl,
            parameter,
            trend,
            testSequence,
            stallTest,
            modbusVm);
        workspace.SdoMonitorSuppressRequested += OnSdoMonitorSuppressRequested;
        return workspace;
    }

    private void OnSdoMonitorSuppressRequested(NodeWorkspaceViewModel workspace, bool suppress)
    {
        lock (_syncRoot)
        {
            if (_syncingSdoMonitorSuppressOption)
                return;

            _suppressSdoMonitorForOnlineNodes = suppress;
            try
            {
                _syncingSdoMonitorSuppressOption = true;
                foreach (var item in Workspaces)
                {
                    if (!ReferenceEquals(item, workspace) &&
                        item.TrendChart.SuppressSdoMonitorDuringRecording != suppress)
                    {
                        item.TrendChart.SuppressSdoMonitorDuringRecording = suppress;
                    }
                }
            }
            finally
            {
                _syncingSdoMonitorSuppressOption = false;
            }

            foreach (var item in Workspaces)
                ApplySdoMonitorMask(item);
        }
    }

    private void ApplySdoMonitorMask(NodeWorkspaceViewModel workspace)
    {
        bool shouldEnableSdoMonitor = !_suppressSdoMonitorForOnlineNodes || !workspace.IsOnline;
        workspace.MotorControl.SetSdoRealtimeMonitorEnabled(shouldEnableSdoMonitor);
    }
}
