using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.MultiNode;

public class MultiNodeCoordinator : IMultiNodeCoordinator, IDisposable
{
    private static readonly SdoRequestOptions PositionReadOptions =
        new(Priority: SdoPriority.Background, MaxQueueDelayMs: 200, Owner: "MultiNodeCoordinator.PositionSequence");

    private readonly IMotorControllerFactory _factory;
    private readonly ISdoClient _sdo;
    private readonly Dictionary<byte, IMotorController> _controllers = new();
    private CancellationTokenSource? _cts;

    public event Action<string>? StatusChanged;
    public bool IsRunning { get; private set; }

    public MultiNodeCoordinator(IMotorControllerFactory factory, ISdoClient sdo)
    {
        _factory = factory;
        _sdo = sdo;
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
                            var (success, userPosition) = await TryReadUserPositionAsync(id, ct);
                            if (!success)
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
        foreach (var ctrl in _controllers.Values)
            (ctrl as IDisposable)?.Dispose();
    }

    private async Task<(bool Success, int UserPosition)> TryReadUserPositionAsync(byte nodeId, CancellationToken ct)
    {
        try
        {
            var result = await _sdo.ReadAsync(nodeId, Cia402ObjectDictionary.UserPosition, PositionReadOptions, ct);
            if (result.Success && result.Data is { Length: >= 4 })
                return (true, BitConverter.ToInt32(result.Data, 0));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Ignore transient SDO failures and retry in next cycle.
        }

        return (false, 0);
    }
}
