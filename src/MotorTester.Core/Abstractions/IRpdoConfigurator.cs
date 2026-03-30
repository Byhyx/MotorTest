using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>RPDO 配置器 — 配置节点的 RPDO 映射 (CIA301 §7.2.2)</summary>
public interface IRpdoConfigurator
{
    /// <summary>配置 RPDO（禁用→写映射→启用）</summary>
    Task<bool> ConfigureAsync(byte nodeId, byte rpdoNumber, RpdoConfig config, CancellationToken ct = default);
}

public class RpdoConfig
{
    /// <summary>指定 COB-ID（不含 bit31 禁用位），为空时沿用原有默认规则</summary>
    public uint? CobId { get; set; }

    /// <summary>传输类型：0xFF = 异步事件驱动，0xFE = 事件驱动，1~240 = 同步</summary>
    public byte TransmissionType { get; set; } = 0xFF;

    /// <summary>映射对象列表，每项为 (Index, SubIndex, BitLength)</summary>
    public List<(ushort Index, byte SubIndex, byte BitLength)> Mappings { get; set; } = [];
}
