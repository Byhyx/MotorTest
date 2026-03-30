using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>RPDO 配置器 (CIA301 §7.2.2)</summary>
public sealed class RpdoConfigurator : IRpdoConfigurator
{
    private readonly ISdoClient _sdo;
    private readonly ILogger<RpdoConfigurator> _logger;
    private const ushort CommParamBase    = 0x1400;
    private const ushort MappingParamBase = 0x1600;

    public RpdoConfigurator(ISdoClient sdo, ILogger<RpdoConfigurator> logger)
    {
        _sdo = sdo;
        _logger = logger;
    }

    public async Task<bool> ConfigureAsync(byte nodeId, byte rpdoNumber, RpdoConfig config, CancellationToken ct = default)
    {
        ushort commIdx    = (ushort)(CommParamBase    + rpdoNumber - 1);
        ushort mappingIdx = (ushort)(MappingParamBase + rpdoNumber - 1);

        uint cobId = config.CobId.HasValue
            ? (config.CobId.Value & 0x7FFFFFFF)
            : await ResolveCobIdAsync(nodeId, rpdoNumber, commIdx, ct);

        _logger.LogDebug("RPDO{RpdoNumber} 禁用 NodeId=0x{NodeId:X2}", rpdoNumber, nodeId);
        if (!await WriteU32(nodeId, new OdAddress(commIdx, 0x01), cobId | 0x80000000, ct)) return false;

        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), 0, ct)) return false;

        for (int i = 0; i < config.Mappings.Count; i++)
        {
            var (index, subIndex, bitLen) = config.Mappings[i];
            uint mapping = ((uint)index << 16) | ((uint)subIndex << 8) | bitLen;
            if (!await WriteU32(nodeId, new OdAddress(mappingIdx, (byte)(i + 1)), mapping, ct)) return false;
        }

        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), (byte)config.Mappings.Count, ct)) return false;
        if (!await WriteU8(nodeId, new OdAddress(commIdx, 0x02), config.TransmissionType, ct)) return false;

        _logger.LogDebug("RPDO{RpdoNumber} 使能 NodeId=0x{NodeId:X2}", rpdoNumber, nodeId);
        return await WriteU32(nodeId, new OdAddress(commIdx, 0x01), cobId, ct);
    }

    private async Task<bool> WriteU8(byte nodeId, OdAddress addr, byte value, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(nodeId, addr, [value], ct);
        return r.Success;
    }

    private async Task<bool> WriteU32(byte nodeId, OdAddress addr, uint value, CancellationToken ct)
    {
        var r = await _sdo.WriteAsync(nodeId, addr, BitConverter.GetBytes(value), ct);
        return r.Success;
    }

    private async Task<uint> ResolveCobIdAsync(byte nodeId, byte rpdoNumber, ushort commIdx, CancellationToken ct)
    {
        var readResult = await _sdo.ReadAsync(nodeId, new OdAddress(commIdx, 0x01), ct);
        _logger.LogDebug("RPDO{RpdoNumber} 读取COB-ID NodeId=0x{NodeId:X2} Success={Success}",
            rpdoNumber, nodeId, readResult.Success);

        if (readResult.Success && readResult.Data != null && readResult.Data.Length >= 4)
        {
            uint rawCobId = BitConverter.ToUInt32(readResult.Data, 0);
            uint cobId = rawCobId & 0x7FFFFFFF;
            if (cobId != 0)
                return cobId;

            uint defaultCobId = GetDefaultCobId(rpdoNumber, nodeId);
            _logger.LogDebug("RPDO{RpdoNumber} COB-ID为0，使用默认 0x{CobId:X8}", rpdoNumber, defaultCobId);
            return defaultCobId;
        }

        uint fallbackCobId = GetDefaultCobId(rpdoNumber, nodeId);
        _logger.LogDebug("RPDO{RpdoNumber} 读取失败，使用默认COB-ID 0x{CobId:X8}", rpdoNumber, fallbackCobId);
        return fallbackCobId;
    }

    private static uint GetDefaultCobId(byte rpdoNumber, byte nodeId)
    {
        uint baseId = rpdoNumber switch { 1 => 0x200u, 2 => 0x300u, 3 => 0x400u, _ => 0x500u };
        return baseId + nodeId;
    }
}
