using System;
using System.Diagnostics;
using System.Buffers.Binary;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>
/// CIA402 电机控制器
/// - 启动时自动配置 4 路 TPDO（与旧项目映射一致）
/// - TPDO1 (0x180+id): 速度/绝对位置/转矩
/// - TPDO2 (0x280+id): 电流/母线电压/报警码
/// - TPDO3 (0x380+id): 线圈温度/模块温度/第二编码器
/// - TPDO4 (0x480+id): 状态字/模式显示/用户位置
/// </summary>
public sealed class MotorController : IMotorController, IDisposable
{
    // CANopen/CIA402 协议时序常量（硬编码，协议规范要求）
    private const int NmtStateChangeDelayMs = 100;  // NMT 状态切换延迟
    private const int EnableStepDelayMs = 50;       // 使能状态机步骤延迟
    private const int HomingPollingMs = 20;         // 回零轮询间隔
    private const int SdoRetryDelayMs = 500;        // SDO 重试间隔
    private const int StatusRefreshTimeoutMs = 500; // 控制字写入后的状态刷新上限
    private static readonly SdoRequestOptions SdoControlOptions =
        new(Priority: SdoPriority.High, Owner: "MotorController.Control");
    private static readonly SdoRequestOptions SdoConfigOptions =
        new(Priority: SdoPriority.Normal, Owner: "MotorController.Config");
    private static readonly SdoRequestOptions SdoInfoReadOptions =
        new(Priority: SdoPriority.Low, Owner: "MotorController.InfoRead");

    private readonly byte _nodeId;
    private readonly ISdoClient _sdo;
    private readonly ICanOpenRouter _router;
    private readonly INmtService _nmt;
    private readonly TpdoMappingConfig _tpdoMapping;
    private IDisposable? _tpdoSub;

    private volatile Cia402State _state = Cia402State.Unknown;
    private MotorRealtimeData _lastData = MotorRealtimeData.Empty;
    private readonly object _dataLock = new();
    private readonly DateTime _monoBaseUtc = DateTime.UtcNow;
    private readonly Stopwatch _monoClock = Stopwatch.StartNew();
    private long _tpdoCycleAnchorStamp;
    private DateTime _tpdoCycleAnchorTimeUtc;
    private const int TpdoCycleAlignWindowMs = 25;

    public Cia402State State => _state;
    public event Action<Cia402State>? StateChanged;
    public event Action<MotorRealtimeData>? DataUpdated;

    public MotorController(byte nodeId, ISdoClient sdo, ICanOpenRouter router, INmtService nmt, TpdoMappingConfig? tpdoMapping = null)
    {
        _nodeId = nodeId;
        _sdo    = sdo;
        _router = router;
        _nmt    = nmt;
        _tpdoMapping = NormalizeTpdoMapping(tpdoMapping);

        _tpdoSub = _router.Subscribe(
            f => f.Id == 0x180u + nodeId || f.Id == 0x280u + nodeId
              || f.Id == 0x380u + nodeId || f.Id == 0x480u + nodeId
              || f.Id == 0x080u + nodeId,
            OnTpdo);
    }

    // ── TPDO 自动配置 ────────────────────────────────────────────────────────

    public async Task<bool> ConfigureTpdoAsync(CancellationToken ct = default)
    {
        // 1. 切换到 Pre-Operational（PDO 参数只能在此状态下修改）
        _nmt.SendCommand(NmtCommand.EnterPreOperational, _nodeId);
        await Task.Delay(NmtStateChangeDelayMs, ct); // 等待节点切换完成

        foreach (var channel in _tpdoMapping.PdoChannels)
        {
            if (!TryBuildTpdoChannel(channel, out var commIdx, out var mappingIdx, out var cobId, out var txType,
                    out var inhibit, out var eventMs, out var syncStartValue, out var entries))
                return false;

            // 禁用 TPDO
            if (!await WriteU32(commIdx, 0x01, cobId | 0x80000000u, ct, SdoConfigOptions)) return false;
            // 传输类型 / 禁止时间 / 事件定时器
            if (!await WriteU8 (commIdx, 0x02, txType,  ct, SdoConfigOptions)) return false;
            if (!await WriteU16(commIdx, 0x03, inhibit, ct, SdoConfigOptions)) return false;
            if (!await WriteU16(commIdx, 0x05, eventMs, ct, SdoConfigOptions)) return false;
            if (syncStartValue > 0 && !await WriteU8(commIdx, 0x06, syncStartValue, ct, SdoConfigOptions)) return false;
            // 清空映射数量
            if (!await WriteU8(mappingIdx, 0x00, 0, ct, SdoConfigOptions)) return false;
            // 写入映射条目
            for (byte i = 0; i < entries.Length; i++)
                if (!await WriteU32(mappingIdx, (byte)(i + 1), entries[i], ct, SdoConfigOptions)) return false;
            // 设置映射数量
            if (!await WriteU8(mappingIdx, 0x00, (byte)entries.Length, ct, SdoConfigOptions)) return false;
            // 启用 TPDO
            if (!await WriteU32(commIdx, 0x01, cobId, ct, SdoConfigOptions)) return false;
        }

        // 2. 切回 Operational，TPDO 开始发送
        _nmt.SendCommand(NmtCommand.StartRemoteNode, _nodeId);
        await Task.Delay(NmtStateChangeDelayMs, ct);
        return true;
    }

    private bool TryBuildTpdoChannel(
        TpdoChannelConfig channel,
        out ushort commIdx,
        out ushort mappingIdx,
        out uint cobId,
        out byte transmissionType,
        out ushort inhibitTime,
        out ushort eventTimerMs,
        out byte syncStartValue,
        out uint[] entries)
    {
        commIdx = 0;
        mappingIdx = 0;
        cobId = 0;
        transmissionType = 0xFF;
        inhibitTime = 0;
        eventTimerMs = 0;
        syncStartValue = 0;
        entries = [];

        if (!TryParseU16(channel.TxPdoIndex, out commIdx) || commIdx < 0x1800 || commIdx > 0x19FF)
            return false;
        mappingIdx = (ushort)(0x1A00 + (commIdx - 0x1800));

        if (!TryParseU32(channel.CobIdOffset, out var cobIdOffset))
            return false;

        cobId = cobIdOffset + _nodeId;
        transmissionType = ClampToByte(channel.TransmissionType);
        inhibitTime = ClampToU16(channel.InhibitTime);
        eventTimerMs = ClampToU16(channel.EventTimerMs);
        syncStartValue = ClampToByte(channel.SyncStartValue);

        var builtEntries = new List<uint>();
        foreach (var entry in channel.Mappings)
        {
            if (!TryParseU16(entry.ObjectIndex, out var objectIndex)
                || !TryParseByte(entry.SubIndex, out var subIndex)
                || entry.BitLength <= 0
                || entry.BitLength > 64)
                return false;

            builtEntries.Add(((uint)objectIndex << 16) | ((uint)subIndex << 8) | (uint)entry.BitLength);
        }

        entries = [.. builtEntries];
        return entries.Length > 0;
    }

    private static TpdoMappingConfig NormalizeTpdoMapping(TpdoMappingConfig? config)
        => config is { PdoChannels.Count: > 0 } ? config : CreateDefaultTpdoMapping();

    private static TpdoMappingConfig CreateDefaultTpdoMapping() => new()
    {
        PdoChannels =
        [
            new()
            {
                TxPdoIndex = "0x1800", CobIdOffset = "0x180", TransmissionType = 255, EventTimerMs = 50, InhibitTime = 50,
                Mappings =
                [
                    new() { ObjectIndex = "0x3000", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x3001", SubIndex = "0x00", BitLength = 32 },
                    new() { ObjectIndex = "0x3004", SubIndex = "0x00", BitLength = 16 },
                ],
            },
            new()
            {
                TxPdoIndex = "0x1801", CobIdOffset = "0x280", TransmissionType = 255, EventTimerMs = 50, InhibitTime = 50,
                Mappings =
                [
                    new() { ObjectIndex = "0x3005", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x3009", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300A", SubIndex = "0x00", BitLength = 32 },
                ],
            },
            new()
            {
                TxPdoIndex = "0x1802", CobIdOffset = "0x380", TransmissionType = 255, EventTimerMs = 50, InhibitTime = 50,
                Mappings =
                [
                    new() { ObjectIndex = "0x300D", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300E", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300F", SubIndex = "0x00", BitLength = 32 },
                ],
            },
            new()
            {
                TxPdoIndex = "0x1803", CobIdOffset = "0x480", TransmissionType = 255, EventTimerMs = 50, InhibitTime = 50,
                Mappings =
                [
                    new() { ObjectIndex = "0x6041", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x6061", SubIndex = "0x00", BitLength = 8 },
                    new() { ObjectIndex = "0x6064", SubIndex = "0x00", BitLength = 32 },
                ],
            },
        ],
    };

    private static byte ClampToByte(int value) => (byte)Math.Clamp(value, byte.MinValue, byte.MaxValue);

    private static ushort ClampToU16(int value) => (ushort)Math.Clamp(value, ushort.MinValue, ushort.MaxValue);

    private static bool TryParseByte(string text, out byte value)
    {
        value = 0;
        if (!TryParseU32(text, out var parsed) || parsed > byte.MaxValue)
            return false;

        value = (byte)parsed;
        return true;
    }

    private static bool TryParseU16(string text, out ushort value)
    {
        value = 0;
        if (!TryParseU32(text, out var parsed) || parsed > ushort.MaxValue)
            return false;

        value = (ushort)parsed;
        return true;
    }

    private static bool TryParseU32(string text, out uint value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value);

        return uint.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    public async Task<bool> ClearPdoConfigAsync(CancellationToken ct = default)
    {
        _nmt.SendCommand(NmtCommand.EnterPreOperational, _nodeId);
        await Task.Delay(NmtStateChangeDelayMs, ct);

        // 清除 4 路 TPDO
        for (byte tpdo = 1; tpdo <= 4; tpdo++)
        {
            ushort commIdx = Cia402ObjectDictionary.Pdo.TpdoCommBase(tpdo);
            ushort mappingIdx = Cia402ObjectDictionary.Pdo.TpdoMappingBase(tpdo);
            uint cobId = (uint)((tpdo switch { 1 => 0x180, 2 => 0x280, 3 => 0x380, _ => 0x480 }) + _nodeId);
            // 1. 禁用 TPDO
            if (!await WriteU32(commIdx, 0x01, cobId | 0x80000000u, ct, SdoConfigOptions)) return false;
            // 2. 清除映射
            if (!await WriteU8(mappingIdx, 0x00, 0, ct, SdoConfigOptions)) return false;
            // 3. 启用 TPDO（保持禁用状态）
            if (!await WriteU32(commIdx, 0x01, 0x80000000u, ct, SdoConfigOptions)) return false;
        }

        // 清除 4 路 RPDO
        for (byte rpdo = 1; rpdo <= 4; rpdo++)
        {
            ushort commIdx = Cia402ObjectDictionary.Pdo.RpdoCommBase(rpdo);
            ushort mappingIdx = Cia402ObjectDictionary.Pdo.RpdoMappingBase(rpdo);
            uint cobId = (uint)((rpdo switch { 1 => 0x200, 2 => 0x300, 3 => 0x400, _ => 0x500 }) + _nodeId);
            // 1. 禁用 RPDO
            if (!await WriteU32(commIdx, 0x01, cobId | 0x80000000u, ct, SdoConfigOptions)) return false;
            // 2. 清除映射
            if (!await WriteU8(mappingIdx, 0x00, 0, ct, SdoConfigOptions)) return false;
            // 3. 启用 RPDO（保持禁用状态）
            if (!await WriteU32(commIdx, 0x01, 0x80000000u, ct, SdoConfigOptions)) return false;
        }

        _nmt.SendCommand(NmtCommand.StartRemoteNode, _nodeId);
        await Task.Delay(NmtStateChangeDelayMs, ct);
        return true;
    }

    // ── 状态机迁移 ──────────────────────────────────────────────────────────

    public async Task<bool> EnableAsync(CancellationToken ct = default)
    {
        if (!await WriteControlWord(0x0080, ct)) return false;
        await Task.Delay(EnableStepDelayMs, ct);
        if (!await WriteControlWord(0x0006, ct)) return false;
        await Task.Delay(EnableStepDelayMs, ct);
        if (!await WriteControlWord(0x0007, ct)) return false;
        await Task.Delay(EnableStepDelayMs, ct);
        var enabled = await WriteControlWord(0x000F, ct);
        if (enabled)
            _ = RefreshStatusWordAsync(CancellationToken.None);
        return enabled;
    }

    public async Task<bool> DisableAsync(CancellationToken ct = default)
        => await WriteControlWord(0x0080, ct);

    public async Task<bool> FaultResetAsync(CancellationToken ct = default)
        => await WriteControlWord(0x0080, ct);

    public async Task<bool> QuickStopAsync(CancellationToken ct = default)
        => await WriteControlWord(0x0002, ct);

    // ── 运动控制 ────────────────────────────────────────────────────────────

    public Task<bool> WriteControlWordAsync(ushort controlWord, CancellationToken ct = default)
        => WriteControlWord(controlWord, ct);

    public async Task<bool> SetModeAsync(Cia402Mode mode, CancellationToken ct = default)
    {
        var r = await _sdo.WriteAsync(_nodeId, Cia402ObjectDictionary.OperationMode, [(byte)mode], SdoControlOptions, ct);
        return r.Success;
    }

    public async Task<bool> SetVelocityAsync(int rpm, CancellationToken ct = default)
    {
        var r = await _sdo.WriteAsync(_nodeId, Cia402ObjectDictionary.TargetVelocity, BitConverter.GetBytes(rpm), SdoControlOptions, ct);
        if (!r.Success) return false;
        // 速度模式下必须保持控制字 0x000F（OperationEnabled），电机才会按目标速度运行
        return await WriteControlWord(0x000F, ct);
    }

    public async Task<bool> StopAsync(CancellationToken ct = default)
        => await SetVelocityAsync(0, ct);

    public async Task<bool> SetPositionAsync(int targetPulse, CancellationToken ct = default)
    {
        // 写目标位置
        if (!await WriteI32(Cia402ObjectDictionary.TargetPosition.Index, Cia402ObjectDictionary.TargetPosition.SubIndex, targetPulse, ct)) return false;
        // 控制字触发新位置指令：bit4=新目标点，bit5=立即生效（允许运动中改写目标）。
        // 单点定位模式（bit5=0）下驱动器只在上一段定位完成后才接受新目标，往复提前换向时新目标会被忽略，
        // 故这里先写 0x000F 清 bit4/bit5 形成上升沿，再写 0x003F（0x0F | bit4 | bit5）立即切换目标点。
        if (!await WriteControlWord(0x000F, ct)) return false;
        await Task.Delay(10, ct);
        return await WriteControlWord(0x003F, ct);
    }

    public async Task<bool> SetProfileVelocityAsync(int rpm, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.ProfileVelocity.Index, Cia402ObjectDictionary.ProfileVelocity.SubIndex, rpm, ct);

    public async Task<bool> SetProfileAccelAsync(int ms, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.ProfileAcceleration.Index, Cia402ObjectDictionary.ProfileAcceleration.SubIndex, ms, ct);

    public async Task<bool> SetProfileDecelAsync(int ms, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.ProfileDeceleration.Index, Cia402ObjectDictionary.ProfileDeceleration.SubIndex, ms, ct);

    public async Task<bool> SetTorqueAsync(int torque01Pct, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.TargetTorque.Index, Cia402ObjectDictionary.TargetTorque.SubIndex, torque01Pct, ct);

    public async Task<bool> SetTorqueMaxSpeedAsync(int rpm, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.Vendor.TorqueMaxSpeed.Index, Cia402ObjectDictionary.Vendor.TorqueMaxSpeed.SubIndex, rpm, ct);

    public async Task<bool> SetTorqueRampAsync(int ms, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.TorqueSlope.Index, Cia402ObjectDictionary.TorqueSlope.SubIndex, ms, ct);

    public async Task<bool> SetVelocityAccelAsync(int ms, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.Vendor.VelocityAcceleration.Index, Cia402ObjectDictionary.Vendor.VelocityAcceleration.SubIndex, ms, ct);

    public async Task<bool> SetVelocityDecelAsync(int ms, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.Vendor.VelocityDeceleration.Index, Cia402ObjectDictionary.Vendor.VelocityDeceleration.SubIndex, ms, ct);

    public async Task<int?> ReadVelocityAccelAsync(CancellationToken ct = default)
        => await ReadI32Async(Cia402ObjectDictionary.Vendor.VelocityAcceleration, ct);

    public async Task<int?> ReadVelocityDecelAsync(CancellationToken ct = default)
        => await ReadI32Async(Cia402ObjectDictionary.Vendor.VelocityDeceleration, ct);

    public async Task<int?> ReadProfileAccelAsync(CancellationToken ct = default)
        => await ReadI32Async(Cia402ObjectDictionary.ProfileAcceleration, ct);

    public async Task<int?> ReadProfileDecelAsync(CancellationToken ct = default)
        => await ReadI32Async(Cia402ObjectDictionary.ProfileDeceleration, ct);

    private async Task<int?> ReadI32Async(OdAddress addr, CancellationToken ct)
    {
        var r = await _sdo.ReadAsync(_nodeId, addr, SdoInfoReadOptions, ct);
        if (!r.Success || r.Data is null || r.Data.Length < 4) return null;
        return BitConverter.ToInt32(r.Data, 0);
    }

    public async Task<bool> HomingBlockingAsync(int timeoutSeconds, CancellationToken ct = default)
    {
        // 1. 写回零方式：堵转回零 0x1F
        if (!await WriteU8(Cia402ObjectDictionary.HomingMethod.Index, Cia402ObjectDictionary.HomingMethod.SubIndex, 0x1F, ct)) return false;
        // 2. 切换到回零模式
        if (!await SetModeAsync(Cia402Mode.Homing, ct)) return false;
        // 3. 使能状态机
        if (!await WriteControlWord(0x0080, ct)) return false;
        if (!await WriteControlWord(0x0006, ct)) return false;
        if (!await WriteControlWord(0x0007, ct)) return false;
        if (!await WriteControlWord(0x000F, ct)) return false;
        // 4. 触发回零 bit4=1
        if (!await WriteControlWord(0x001F, ct)) return false;
        // 5. 轮询状态字，bit15=1表示原点定位成功
        int maxIterations = timeoutSeconds * 50; // 每次延迟20ms
        for (int i = 0; i < maxIterations; i++)
        {
            await Task.Delay(HomingPollingMs, ct);
            var r = await _sdo.ReadAsync(_nodeId, Cia402ObjectDictionary.StatusWord, SdoControlOptions, ct);
            if (!r.Success || r.Data is null || r.Data.Length < 2) continue;
            ushort sw = BitConverter.ToUInt16(r.Data, 0);
            UpdateState(sw);
            if ((sw & 0x8000) != 0) return true;  // bit15=1 原点定位成功
        }
        return false;
    }

    public async Task<bool> HomingSetCurrentAsync(CancellationToken ct = default)
    {
        // 1. 写回零方式：记录当前位置为原点 0x23
        if (!await WriteU8(Cia402ObjectDictionary.HomingMethod.Index, Cia402ObjectDictionary.HomingMethod.SubIndex, 0x23, ct)) return false;
        // 2. 切换到回零模式
        if (!await SetModeAsync(Cia402Mode.Homing, ct)) return false;
        // 3. 使能状态机
        if (!await WriteControlWord(0x0080, ct)) return false;
        if (!await WriteControlWord(0x0006, ct)) return false;
        if (!await WriteControlWord(0x0007, ct)) return false;
        if (!await WriteControlWord(0x000F, ct)) return false;
        // 4. 触发回零 bit4=1，执行后当前位置立即归零
        return await WriteControlWord(0x001F, ct);
    }
    public async Task<bool> SetHomingParam2034Async(int value, CancellationToken ct = default)
        => await WriteI32(Cia402ObjectDictionary.Vendor.HomingParam2034.Index, Cia402ObjectDictionary.Vendor.HomingParam2034.SubIndex, value, ct);

    public async Task<string> ReadFirmwareVersionAsync(CancellationToken ct = default)
    {
        // 最多重试 3 次，每次间隔 500ms，应对节点刚切换时 SDO 未就绪的情况
        for (int i = 0; i < 3; i++)
        {
            if (i > 0) await Task.Delay(SdoRetryDelayMs, ct);
            var r = await _sdo.ReadAsync(_nodeId, Cia402ObjectDictionary.Vendor.FirmwareVersion, SdoInfoReadOptions, ct);
            if (!r.Success || r.Data is null || r.Data.Length == 0) continue;

            // 按无符号整数解析，转十进制显示
            uint value = r.Data.Length switch
            {
                1 => r.Data[0],
                2 => BitConverter.ToUInt16(r.Data, 0),
                4 => BitConverter.ToUInt32(r.Data, 0),
                _ => r.Data[0]
            };
            return value.ToString();
        }
        return "未知";
    }
    private async Task<bool> WriteControlWord(ushort cw, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(_nodeId, Cia402ObjectDictionary.ControlWord, BitConverter.GetBytes(cw), SdoControlOptions, ct);
        return r.Success;
    }

    private async Task RefreshStatusWordAsync(CancellationToken ct)
    {
        using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        refreshCts.CancelAfter(StatusRefreshTimeoutMs);

        try
        {
            var r = await _sdo.ReadAsync(_nodeId, Cia402ObjectDictionary.StatusWord, SdoControlOptions, refreshCts.Token);
            if (!r.Success || r.Data is null || r.Data.Length < 2) return;
            ushort sw = BitConverter.ToUInt16(r.Data, 0);
            UpdateState(sw);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
    }

    private void UpdateState(ushort sw)
    {
        var newState = Cia402StatusWord.Decode(sw);
        MotorRealtimeData data;
        lock (_dataLock)
        {
            data = _lastData with { StatusWord = sw, State = newState, Timestamp = GetMonotonicNowUtc() };
            _lastData = data;
        }
        DataUpdated?.Invoke(data);
        if (newState != _state)
        {
            _state = newState;
            StateChanged?.Invoke(newState);
        }
    }

    private void OnTpdo(CanFrame frame)
    {
        uint id = frame.Id;
        Span<byte> d = stackalloc byte[8];
        frame.CopyTo(d);
        MotorRealtimeData data;

        if (id == 0x180u + _nodeId && frame.DataLength >= 8)
        {
            lock (_dataLock)
            {
                var ts = ResolveAlignedTpdoTimestamp(id);
                data = _lastData with
                {
                    ActualVelocity   = BinaryPrimitives.ReadInt16LittleEndian(d.Slice(0, 2)),
                    AbsolutePosition = BinaryPrimitives.ReadInt32LittleEndian(d.Slice(2, 4)),
                    ActualTorque     = BinaryPrimitives.ReadInt16LittleEndian(d.Slice(6, 2)),
                    Timestamp        = ts
                };
                _lastData = data;
            }
            DataUpdated?.Invoke(data);
        }
        else if (id == 0x280u + _nodeId && frame.DataLength >= 8)
        {
            lock (_dataLock)
            {
                var ts = ResolveAlignedTpdoTimestamp(id);
                data = _lastData with
                {
                    ActualCurrent = BinaryPrimitives.ReadInt16LittleEndian(d.Slice(0, 2)),
                    BusVoltage    = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(2, 2)),
                    AlarmCode     = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(4, 4)),
                    Timestamp     = ts
                };
                _lastData = data;
            }
            DataUpdated?.Invoke(data);
        }
        else if (id == 0x380u + _nodeId && frame.DataLength >= 8)
        {
            lock (_dataLock)
            {
                var ts = ResolveAlignedTpdoTimestamp(id);
                data = _lastData with
                {
                    CoilTemperature   = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(0, 2)),
                    ModuleTemperature = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(2, 2)),
                    Encoder2Position  = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(4, 4)),
                    Timestamp         = ts
                };
                _lastData = data;
            }
            DataUpdated?.Invoke(data);
        }
        else if (id == 0x480u + _nodeId && frame.DataLength >= 7)
        {
            ushort sw = BinaryPrimitives.ReadUInt16LittleEndian(d.Slice(0, 2));
            var newState = Cia402StatusWord.Decode(sw);
            lock (_dataLock)
            {
                var ts = ResolveAlignedTpdoTimestamp(id);
                data = _lastData with
                {
                    StatusWord   = sw,
                    State        = newState,
                    ActualMode   = d[2],
                    UserPosition = BinaryPrimitives.ReadInt32LittleEndian(d.Slice(3, 4)),
                    Timestamp    = ts
                };
                _lastData = data;
            }
            DataUpdated?.Invoke(data);
            if (newState != _state)
            {
                _state = newState;
                StateChanged?.Invoke(newState);
            }
        }
        else if (id == 0x080u + _nodeId && frame.DataLength >= 4)
        {
            // EMCY 报文：按设备约定提取最后 4 字节，内容与 0x300A 一致。
            var emcyAlarmCode = BinaryPrimitives.ReadUInt32LittleEndian(d.Slice(d.Length - 4, 4));
            lock (_dataLock)
            {
                data = _lastData with
                {
                    AlarmCode = emcyAlarmCode,
                    Timestamp = GetMonotonicNowUtc()
                };
                _lastData = data;
            }
            DataUpdated?.Invoke(data);
        }
    }

    private DateTime GetMonotonicNowUtc() => _monoBaseUtc + _monoClock.Elapsed;

    private DateTime ResolveAlignedTpdoTimestamp(uint cobId)
    {
        long nowStamp = Stopwatch.GetTimestamp();
        bool startNewCycle = _tpdoCycleAnchorStamp == 0
                             || cobId == 0x180u + _nodeId
                             || ElapsedMs(_tpdoCycleAnchorStamp, nowStamp) > TpdoCycleAlignWindowMs;

        if (startNewCycle)
        {
            _tpdoCycleAnchorStamp = nowStamp;
            _tpdoCycleAnchorTimeUtc = GetMonotonicNowUtc();
        }

        return _tpdoCycleAnchorTimeUtc;
    }

    private static double ElapsedMs(long startStamp, long endStamp)
        => (endStamp - startStamp) * 1000.0 / Stopwatch.Frequency;

    private async Task<bool> WriteU8(ushort index, byte sub, byte value, CancellationToken ct, SdoRequestOptions? options = null)
        => (await _sdo.WriteAsync(_nodeId, new OdAddress(index, sub), [value], options ?? SdoControlOptions, ct)).Success;

    private async Task<bool> WriteU16(ushort index, byte sub, ushort value, CancellationToken ct, SdoRequestOptions? options = null)
        => (await _sdo.WriteAsync(_nodeId, new OdAddress(index, sub), BitConverter.GetBytes(value), options ?? SdoControlOptions, ct)).Success;

    private async Task<bool> WriteU32(ushort index, byte sub, uint value, CancellationToken ct, SdoRequestOptions? options = null)
        => (await _sdo.WriteAsync(_nodeId, new OdAddress(index, sub), BitConverter.GetBytes(value), options ?? SdoControlOptions, ct)).Success;

    private async Task<bool> WriteI32(ushort index, byte sub, int value, CancellationToken ct, SdoRequestOptions? options = null)
        => (await _sdo.WriteAsync(_nodeId, new OdAddress(index, sub), BitConverter.GetBytes(value), options ?? SdoControlOptions, ct)).Success;

    public void Dispose() => _tpdoSub?.Dispose();
}
