using MotorTester.Core.PowerCycle;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.PowerCycle;

public class PowerCycleEngineTests
{
    [Fact]
    public void TryReadInt32_ShouldReturnFalse_WhenResultIsNull()
    {
        var ok = PowerCycleEngine.TryReadInt32(null, out var value);

        Assert.False(ok);
        Assert.Equal(0, value);
    }

    [Fact]
    public void TryReadInt32_ShouldReturnFalse_WhenDataMissing()
    {
        var result = SdoResult.Ok([]);

        var ok = PowerCycleEngine.TryReadInt32(result, out var value);

        Assert.False(ok);
        Assert.Equal(0, value);
    }

    [Fact]
    public void TryReadInt32_ShouldReturnTrue_WhenDataHasFourBytes()
    {
        var expected = 123456;
        var result = SdoResult.Ok(BitConverter.GetBytes(expected));

        var ok = PowerCycleEngine.TryReadInt32(result, out var value);

        Assert.True(ok);
        Assert.Equal(expected, value);
    }
}
