using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.CanOpen;

/// <summary>RPDO 配置器 (CIA301 §7.2.2)</summary>
public sealed class RpdoConfigurator : IRpdoConfigurator
{
    private readonly ISdoClient _sdo;
    private const ushort CommParamBase    = 0x1400;
    private const ushort MappingParamBase = 0x1600;

    public RpdoConfigurator(ISdoClient sdo) => _sdo = sdo;

    public async Task<bool> ConfigureAsync(byte nodeId, byte rpdoNumber, RpdoConfig config, CancellationToken ct = default)
    {
        ushort commIdx    = (ushort)(CommParamBase    + rpdoNumber - 1);
        ushort mappingIdx = (ushort)(MappingParamBase + rpdoNumber - 1);

        var readResult = await _sdo.ReadAsync(nodeId, new OdAddress(commIdx, 0x01), ct);
        if (!readResult.Success) return false;

        uint cobId = BitConverter.ToUInt32(readResult.Data!, 0);
        cobId |= 0x80000000;
        if (!await WriteU32(nodeId, new OdAddress(commIdx, 0x01), cobId, ct)) return false;

        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), 0, ct)) return false;

        for (int i = 0; i < config.Mappings.Count; i++)
        {
            var (index, subIndex, bitLen) = config.Mappings[i];
            uint mapping = ((uint)index << 16) | ((uint)subIndex << 8) | bitLen;
            if (!await WriteU32(nodeId, new OdAddress(mappingIdx, (byte)(i + 1)), mapping, ct)) return false;
        }

        if (!await WriteU8(nodeId, new OdAddress(mappingIdx, 0x00), (byte)config.Mappings.Count, ct)) return false;
        if (!await WriteU8(nodeId, new OdAddress(commIdx, 0x02), config.TransmissionType, ct)) return false;

        cobId &= ~0x80000000u;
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
}
