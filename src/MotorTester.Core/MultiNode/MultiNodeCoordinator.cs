using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Core.MultiNode;

public class MultiNodeCoordinator : IMultiNodeCoordinator, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly ICanBus _canBus;
    private readonly ISdoClient _sdo;
    private readonly IRpdoConfigurator _rpdoConfig;
    private readonly INmtService _nmt;
    private readonly ISettingsService _settings;
    private readonly Dictionary<byte, IMotorController> _controllers = new();
    private CancellationTokenSource? _cts;
    private InterpolationSyncTimer? _syncTimer;

    public event Action<string>? StatusChanged;
    public bool IsRunning { get; private set; }

    public MultiNodeCoordinator(IMotorControllerFactory factory, ICanBus canBus, ISdoClient sdo, IRpdoConfigurator rpdoConfig, INmtService nmt, ISettingsService settings)
    {
        _factory = factory;
        _canBus = canBus;
        _sdo = sdo;
        _rpdoConfig = rpdoConfig;
        _nmt = nmt;
        _settings = settings;
    }

    private IMotorController GetController(byte nodeId)
    {
        if (!_controllers.TryGetValue(nodeId, out var ctrl))
        {
            ctrl = _factory.Create(nodeId);
            _controllers[nodeId] = ctrl;
        }
        return ctrl;
    }

    public async Task EnableNodesAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(id => GetController(id).EnableAsync(ct));
        await Task.WhenAll(tasks);
        StatusChanged?.Invoke($"已使能节点: {string.Join(", ", nodeIds.Select(id => $"0x{id:X2}"))}");
    }

    public async Task DisableNodesAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(id => GetController(id).DisableAsync(ct));
        await Task.WhenAll(tasks);
        StatusChanged?.Invoke($"已去使能节点: {string.Join(", ", nodeIds.Select(id => $"0x{id:X2}"))}");
    }

    public async Task FaultResetNodesAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(id => GetController(id).FaultResetAsync(ct));
        await Task.WhenAll(tasks);
        StatusChanged?.Invoke($"已清除报错: {string.Join(", ", nodeIds.Select(id => $"0x{id:X2}"))}");
    }

    public async Task SetZeroAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var failed = new List<byte>();
        foreach (var id in nodeIds)
        {
            ct.ThrowIfCancellationRequested();
            var ctrl = GetController(id);
            var ok = await ctrl.HomingSetCurrentAsync(ct);
            if (!ok) failed.Add(id);
        }

        if (failed.Count == 0)
        {
            StatusChanged?.Invoke($"已记录零点: {string.Join(", ", nodeIds.Select(id => $"0x{id:X2}"))}");
            return;
        }

        StatusChanged?.Invoke($"SetZero failed nodes: {string.Join(", ", failed.Select(id => $"0x{id:X2}"))}");
    }

    public async Task SetVelocityAsync(byte[] nodeIds, int rpm, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(async id =>
        {
            var ctrl = GetController(id);
            await ctrl.SetModeAsync(Protocols.Cia402Mode.ProfileVelocity, ct);
            await ctrl.SetVelocityAsync(rpm, ct);
        });
        await Task.WhenAll(tasks);
    }

    public async Task StopAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(id => GetController(id).StopAsync(ct));
        await Task.WhenAll(tasks);
    }

    public async Task ConfigureRpdoAsync(byte[] nodeIds, CancellationToken ct = default)
    {
        var cfg = _settings.Current.MultiNodeLinkage?.RpdoMapping ?? new RpdoMappingConfig();
        StatusChanged?.Invoke($"RPDO配置: RPDO1={cfg.InterpolationModeObjects.Count}项（插补模式）");

        foreach (var id in nodeIds)
        {
            _nmt.SendCommand(NmtCommand.EnterPreOperational, id);
            await Task.Delay(50, ct);

            var interpConfig = new RpdoConfig
            {
                TransmissionType = cfg.InterpolationModeTransmissionType,
                Mappings = cfg.InterpolationModeObjects.Select(o => (o.Index, o.SubIndex, o.BitLength)).ToList()
            };
            await _rpdoConfig.ConfigureAsync(id, 1, interpConfig, ct);

            _nmt.SendCommand(NmtCommand.StartRemoteNode, id);
            await Task.Delay(50, ct);
        }
        StatusChanged?.Invoke("RPDO配置完成");
    }

    public void StartPositionSequence(byte[] nodeIds, List<Dictionary<byte, int>> positionList, int tolerance, int cycles, int velocity, int accelMs, int decelMs)
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => PositionSequenceLoop(nodeIds, positionList, tolerance, cycles, velocity, accelMs, decelMs, _cts.Token));
    }

    public void StopPositionSequence()
    {
        _cts?.Cancel();
        IsRunning = false;
    }

    private async Task PositionSequenceLoop(byte[] nodeIds, List<Dictionary<byte, int>> positionList, int tolerance, int cycles, int velocity, int accelMs, int decelMs, CancellationToken ct)
    {
        try
        {
            // 1. 预先配置：模式 + 加减速 + 使能（仅未使能的电机）
            foreach (var id in nodeIds)
            {
                var ctrl = GetController(id);
                await ctrl.SetModeAsync(Protocols.Cia402Mode.ProfilePosition, ct);
                await ctrl.SetProfileAccelAsync(accelMs, ct);
                await ctrl.SetProfileDecelAsync(decelMs, ct);
                await ctrl.SetProfileVelocityAsync(velocity, ct);

                if (ctrl.State != Protocols.Cia402State.OperationEnabled)
                {
                    await ctrl.EnableAsync(ct);
                }
            }
            await Task.Delay(100, ct);

            StatusChanged?.Invoke("位置序列初始化完成");

            // 2. 确保所有节点NMT状态为Operational
            foreach (var id in nodeIds)
            {
                var nmtState = _nmt.GetNodeState(id);
                if (nmtState != Protocols.NmtState.Operational)
                {
                    _nmt.SendCommand(NmtCommand.StartRemoteNode, id);
                    await Task.Delay(50, ct);
                }
            }

            int cycleCount = 0;
            while (cycles == 0 || cycleCount < cycles)
            {
                if (ct.IsCancellationRequested) break;
                cycleCount++;

                for (int i = 0; i < positionList.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    var row = positionList[i];
                    StatusChanged?.Invoke($"执行位置点 {i + 1}/{positionList.Count} (循环 {cycleCount}{(cycles > 0 ? $"/{cycles}" : "")})");

                    // 使用SDO发送位置命令
                    foreach (var id in nodeIds.Where(row.ContainsKey))
                    {
                        var ctrl = GetController(id);
                        await ctrl.SetPositionAsync(row[id], ct);
                    }

                    // 等待到位（最多30秒超时）
                    var startTime = DateTime.Now;
                    while (!ct.IsCancellationRequested)
                    {
                        await Task.Delay(100, ct);
                        bool allReached = true;
                        foreach (var id in nodeIds.Where(row.ContainsKey))
                        {
                            var ctrl = GetController(id);
                            var data = await Task.Run(() =>
                            {
                                IMotorController? c = ctrl;
                                MotorRealtimeData? latest = null;
                                void Handler(MotorRealtimeData d) => latest = d;
                                c.DataUpdated += Handler;
                                Thread.Sleep(50);
                                c.DataUpdated -= Handler;
                                return latest;
                            });

                            int diff = data != null ? Math.Abs(data.UserPosition - row[id]) : int.MaxValue;

                            if (data == null || diff > tolerance)
                            {
                                allReached = false;
                                break;
                            }
                        }
                        if (allReached) break;

                        // 超时检查
                        if ((DateTime.Now - startTime).TotalSeconds > 30)
                        {
                            StatusChanged?.Invoke($"位置点 {i + 1} 等待超时");
                            break;
                        }
                    }
                }
            }
            StatusChanged?.Invoke("位置序列执行完成");
        }
        catch (OperationCanceledException) { StatusChanged?.Invoke("位置序列已停止"); }
        catch (Exception ex) { StatusChanged?.Invoke($"位置序列错误: {ex.Message}"); }
        finally { IsRunning = false; }
    }

    public async Task ConfigureInterpolationAsync(byte[] nodeIds, int periodMs, CancellationToken ct = default)
    {
        await ConfigureRpdoAsync(nodeIds, ct);
        foreach (var id in nodeIds)
        {
            await _sdo.WriteAsync(id, new OdAddress(0x1016, 0x00), BitConverter.GetBytes(1000), ct);
            await _sdo.WriteAsync(id, new OdAddress(0x60C2, 0x01), new byte[] { (byte)periodMs }, ct);
            await GetController(id).SetModeAsync(Protocols.Cia402Mode.Interpolated, ct);
        }
        StatusChanged?.Invoke("插补模式配置完成");
    }

    public void StartInterpolation(byte[] nodeIds, List<Dictionary<byte, int>> positionList, int periodMs)
    {
        if (IsRunning) return;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        _syncTimer = new InterpolationSyncTimer(_canBus);
        _syncTimer.Start(periodMs);
        _ = Task.Run(() => InterpolationLoop(nodeIds, positionList, _cts.Token));
    }

    public void StopInterpolation()
    {
        _syncTimer?.Stop();
        _cts?.Cancel();
        IsRunning = false;
    }

    private async Task InterpolationLoop(byte[] nodeIds, List<Dictionary<byte, int>> positionList, CancellationToken ct)
    {
        try
        {
            foreach (var row in positionList)
            {
                if (ct.IsCancellationRequested) break;
                foreach (var id in nodeIds.Where(row.ContainsKey))
                {
                    var data = BitConverter.GetBytes(row[id]);
                    _canBus.Send(new CanFrame { Id = (uint)(0x200 + id), Data = data });
                }
                await Task.Delay(10, ct);
            }
            StatusChanged?.Invoke("插补序列执行完成");
        }
        catch (OperationCanceledException) { StatusChanged?.Invoke("插补序列已停止"); }
        finally { IsRunning = false; _syncTimer?.Stop(); }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _syncTimer?.Dispose();
        foreach (var ctrl in _controllers.Values)
            (ctrl as IDisposable)?.Dispose();
    }
}
