using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Tests.Abstractions;

public sealed class CanTrafficGateTests
{
    [Fact]
    public void PauseForFirmwareUpgrade_PausesUntilScopeDisposed()
    {
        var gate = new CanTrafficGate();

        Assert.False(gate.IsPaused);
        using (gate.PauseForFirmwareUpgrade())
        {
            Assert.True(gate.IsPaused);
        }
        Assert.False(gate.IsPaused);
    }

    [Fact]
    public void PauseForFirmwareUpgrade_NestedScopes_ResumeAfterLastDispose()
    {
        var gate = new CanTrafficGate();
        var first = gate.PauseForFirmwareUpgrade();
        var second = gate.PauseForFirmwareUpgrade();

        first.Dispose();
        Assert.True(gate.IsPaused);
        first.Dispose(); // 重复 Dispose 不重复减计数
        Assert.True(gate.IsPaused);

        second.Dispose();
        Assert.False(gate.IsPaused);
    }
}
