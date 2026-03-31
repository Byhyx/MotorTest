using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Core.MultiNode;

public class MultiNodeCoordinator : IMultiNodeCoordinator, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly ISettingsService _settings;
    private readonly Dictionary<byte, IMotorController> _controllers = new();
    private readonly Dictionary<byte, Action<MotorRealtimeData>> _dataHandlers = new();
    private readonly Dictionary<byte, MotorRealtimeData> _latestDataByNode = new();
    private readonly object _dataSync = new();
    private CancellationTokenSource? _cts;

    public event Action<string>? StatusChanged;
    public bool IsRunning { get; private set; }

    public MultiNodeCoordinator(IMotorControllerFactory factory, ISettingsService settings)
    {
        _factory = factory;
        _settings = settings;
    }

    private IMotorController GetController(byte nodeId)
    {
        if (!_controllers.TryGetValue(nodeId, out var ctrl))
        {
            ctrl = _factory.Create(nodeId);
            _controllers[nodeId] = ctrl;

            Action<MotorRealtimeData> handler = data =>
            {
                lock (_dataSync)
                {
                    _latestDataByNode[nodeId] = data;
                }
            };
            ctrl.DataUpdated += handler;
            _dataHandlers[nodeId] = handler;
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
                            if (!TryGetLatestUserPosition(id, out int userPosition))
                            {
                                allReached = false;
                                break;
                            }

                            int diff = Math.Abs(userPosition - row[id]);
                            if (diff > tolerance)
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

    public void Dispose()
    {
        _cts?.Cancel();
        foreach (var (nodeId, ctrl) in _controllers)
        {
            if (_dataHandlers.TryGetValue(nodeId, out var handler))
                ctrl.DataUpdated -= handler;
            (ctrl as IDisposable)?.Dispose();
        }
    }

    private bool TryGetLatestUserPosition(byte nodeId, out int userPosition)
    {
        lock (_dataSync)
        {
            if (_latestDataByNode.TryGetValue(nodeId, out var latest))
            {
                userPosition = latest.UserPosition;
                return true;
            }
        }

        userPosition = 0;
        return false;
    }
}
