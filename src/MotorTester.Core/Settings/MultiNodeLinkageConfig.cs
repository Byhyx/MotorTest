namespace MotorTester.Core.Settings;

public record MultiNodeLinkageConfig
{
    public int JogVelocity { get; init; } = 100;
    public int PositionTolerance { get; init; } = 100;
    public int PositionVelocity { get; init; } = 500;
    public int PositionAccelMs { get; init; } = 100;
    public int PositionDecelMs { get; init; } = 100;
    public int InterpolationPeriodMs { get; init; } = 10;
    public RpdoMappingConfig RpdoMapping { get; init; } = new();
}

public record RpdoMappingConfig
{
    public List<RpdoObjectMapping> InterpolationModeObjects { get; init; } = new()
    {
        new(0x60C1, 0x01, 32)   // RPDO3: 插补位置数据 4字节
    };
    public byte InterpolationModeTransmissionType { get; init; } = 0x01;
}

public record RpdoObjectMapping(ushort Index, byte SubIndex, byte BitLength);
