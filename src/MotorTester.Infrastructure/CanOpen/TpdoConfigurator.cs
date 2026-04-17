using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>TPDO 配置器 (CIA301 §7.2.3)</summary>
public sealed class TpdoConfigurator : ITpdoConfigurator
{
    private readonly ISdoClient _sdo;

    // TPDO 通信参数基地址 0x1800~0x1803，映射参数基地址 0x1A00~0x1A03
    private const ushort CommParamBase    = 0x1800;
    private const ushort MappingParamBase = 0x1A00;

    public TpdoConfigurator(ISdoClient sdo) => _sdo = sdo;

    public async Task<bool> ConfigureAsync(byte nodeId, byte tpdoNumber, TpdoConfig config, CancellationToken ct = default)
    {
        ushort commIdx    = (ushort)(CommParamBase    + tpdoNumber - 1);
        ushort mappingIdx = (ushort)(MappingParamBase + tpdoNumber - 1);

        // 1. 计算目标 COB-ID（优先使用配置值；未指定时沿用原有默认规则）
        uint cobId = config.CobId.HasValue
            ? (config.CobId.Value & 0x7FFFFFFF)
            : await ResolveCobIdAsync(nodeId, tpdoNumber, commIdx, ct);

        // 禁用 TPDO
        if (!await WriteU32(nodeId, new OdAddress(commIdx, 0x01), cobId | 0x80000000, ct)) return false;

        // 2. 清空映射数量
        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), 0, ct)) return false;

        // 3. 写入各映射条目
        for (int i = 0; i < config.Mappings.Count; i++)
        {
            var (index, subIndex, bitLen) = config.Mappings[i];
            uint mapping = ((uint)index << 16) | ((uint)subIndex << 8) | bitLen;
            if (!await WriteU32(nodeId, new OdAddress(mappingIdx, (byte)(i + 1)), mapping, ct)) return false;
        }

        // 4. 写入映射数量
        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), (byte)config.Mappings.Count, ct)) return false;

        // 5. 写入传输类型
        if (!await WriteU8(nodeId, new OdAddress(commIdx, 0x02), config.TransmissionType, ct)) return false;

        // 6. 写入禁止时间
        if (!await WriteU16(nodeId, new OdAddress(commIdx, 0x03), config.InhibitTime, ct)) return false;

        // 7. 写入事件定时器（允许写0清除旧值）
        if (!await WriteU16(nodeId, new OdAddress(commIdx, 0x05), config.EventTimerMs, ct)) return false;

        // 8. 启用 TPDO
        return await WriteU32(nodeId, new OdAddress(commIdx, 0x01), cobId, ct);
    }

    private async Task<bool> WriteU8(byte nodeId, OdAddress addr, byte value, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(nodeId, addr, [value], ct);
        return r.Success;
    }

    private async Task<bool> WriteU16(byte nodeId, OdAddress addr, ushort value, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(nodeId, addr, BitConverter.GetBytes(value), ct);
        return r.Success;
    }

    private async Task<bool> WriteU32(byte nodeId, OdAddress addr, uint value, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(nodeId, addr, BitConverter.GetBytes(value), ct);
        return r.Success;
    }

    private async Task<uint> ResolveCobIdAsync(byte nodeId, byte tpdoNumber, ushort commIdx, CancellationToken ct)
    {
        var readResult = await _sdo.ReadAsync(nodeId, new OdAddress(commIdx, 0x01), ct);
        if (readResult.Success && readResult.Data != null && readResult.Data.Length >= 4)
        {
            uint cobId = BitConverter.ToUInt32(readResult.Data, 0) & 0x7FFFFFFF;
            if (cobId != 0)
                return cobId;
        }

        // 默认COB-ID: TPDO1=0x180, TPDO2=0x280, TPDO3=0x380, TPDO4=0x480
        uint baseId = tpdoNumber switch { 1 => 0x180u, 2 => 0x280u, 3 => 0x380u, _ => 0x480u };
        return baseId + nodeId;
    }
}
