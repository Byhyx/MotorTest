using MotorTester.Core.Peripherals;

namespace MotorTester.Core.Tests.Peripherals;

public class DynamometerTorqueTableTests
{
    private static DynamometerTorqueTable CreateTable()
    {
        return new DynamometerTorqueTable(
            50,
            [
                new DynamometerTorquePoint(0, 0.5),
                new DynamometerTorquePoint(10, 0.6),
                new DynamometerTorquePoint(20, 0.72)
            ]);
    }

    [Fact]
    public void TryMapTargetTorque_ShouldMapNearest_WhenTargetNearBoundary()
    {
        var table = CreateTable();

        var below = table.TryMapTargetTorque(0.47, out var belowStep, out _);
        var above = table.TryMapTargetTorque(0.75, out var aboveStep, out _);

        Assert.True(below);
        Assert.Equal((byte)0, belowStep);
        Assert.True(above);
        Assert.Equal((byte)20, aboveStep);
    }

    [Fact]
    public void TryMapTargetTorque_ShouldReturnFalse_WhenTargetClearlyOutOfRange()
    {
        var table = CreateTable();

        var below = table.TryMapTargetTorque(0.3, out _, out _);
        var above = table.TryMapTargetTorque(0.9, out _, out _);

        Assert.False(below);
        Assert.False(above);
    }

    [Fact]
    public void GetTorqueRange_ShouldReturnMinMax()
    {
        var table = CreateTable();

        var (minTorqueNm, maxTorqueNm) = table.GetTorqueRange();

        Assert.Equal(0.5, minTorqueNm, 6);
        Assert.Equal(0.72, maxTorqueNm, 6);
    }
}
