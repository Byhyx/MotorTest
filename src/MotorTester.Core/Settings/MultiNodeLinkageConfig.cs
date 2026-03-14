namespace MotorTester.Core.Settings;

public record MultiNodeLinkageConfig
{
    public int JogVelocity { get; init; } = 100;
    public int PositionTolerance { get; init; } = 100;
    public int PositionVelocity { get; init; } = 500;
    public int PositionAccelMs { get; init; } = 100;
    public int PositionDecelMs { get; init; } = 100;
}
