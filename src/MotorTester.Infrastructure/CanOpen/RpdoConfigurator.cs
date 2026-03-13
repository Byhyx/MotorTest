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

        // 读取当前COB-ID，如果失败或为0则使用默认值
        uint cobId;
        var readResult = await _sdo.ReadAsync(nodeId, new OdAddress(commIdx, 0x01), ct);
        System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 读取结果: Success={readResult.Success}, DataLen={readResult.Data?.Length ?? 0}");
        if (readResult.Data != null && readResult.Data.Length >= 4)
        {
            System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 原始数据: {BitConverter.ToString(readResult.Data)}");
        }

        if (readResult.Success && readResult.Data != null && readResult.Data.Length >= 4)
        {
            uint rawCobId = BitConverter.ToUInt32(readResult.Data, 0);
            cobId = rawCobId & 0x7FFFFFFF; // 清除bit31

            // 如果读取到的COB-ID为0，使用默认值
            if (cobId == 0)
            {
                uint baseId = rpdoNumber switch { 1 => 0x200u, 2 => 0x300u, 3 => 0x400u, _ => 0x500u };
                cobId = baseId + nodeId;
                System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} COB-ID为0，使用默认: 0x{cobId:X8}");
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 读取COB-ID: 0x{cobId:X8}");
            }
        }
        else
        {
            // 默认COB-ID: RPDO1=0x200, RPDO2=0x300, RPDO3=0x400, RPDO4=0x500
            uint baseId = rpdoNumber switch { 1 => 0x200u, 2 => 0x300u, 3 => 0x400u, _ => 0x500u };
            cobId = baseId + nodeId;
            System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 读取失败，使用默认COB-ID: 0x{cobId:X8}");
        }

        // 禁用RPDO
        System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 禁用: 0x{(cobId | 0x80000000):X8}");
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

        // 使能RPDO
        System.Diagnostics.Debug.WriteLine($"RPDO{rpdoNumber} 使能: 0x{cobId:X8}");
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
