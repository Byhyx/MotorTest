using MotorTester.Core.Abstractions;
using MotorTester.Core.MultiNode;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;

namespace MotorTester.Core.Tests.MultiNode;

public class MultiNodeCoordinatorTests
{
    [Fact]
    public async Task StartPositionSequence_ShouldFinish_WhenControllerPublishesPosition()
    {
        var motor = new FakeMotorController();
        var factory = new FakeMotorControllerFactory(motor);
        var settings = new FakeSettingsService();
        using var coordinator = new MultiNodeCoordinator(factory, settings);

        coordinator.StartPositionSequence(
            [0x01],
            [new Dictionary<byte, int> { [0x01] = 100 }],
            tolerance: 5,
            cycles: 1,
            velocity: 200,
            accelMs: 100,
            decelMs: 100);

        var timeoutAt = DateTime.UtcNow.AddSeconds(3);
        while (coordinator.IsRunning && DateTime.UtcNow < timeoutAt)
            await Task.Delay(20);

        Assert.False(coordinator.IsRunning);
        Assert.Equal(1, motor.SetPositionCallCount);
    }

    private sealed class FakeMotorControllerFactory : IMotorControllerFactory
    {
        private readonly IMotorController _controller;

        public FakeMotorControllerFactory(IMotorController controller)
        {
            _controller = controller;
        }

        public IMotorController Create(byte nodeId) => _controller;
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public Task SaveAsync() => Task.CompletedTask;
        public TpdoMappingConfig LoadTpdoMapping() => new();
        public Task SaveTpdoMappingAsync(TpdoMappingConfig config) => Task.CompletedTask;
    }

    private sealed class FakeMotorController : IMotorController
    {
        public Cia402State State { get; private set; } = Cia402State.SwitchOnDisabled;

        public event Action<Cia402State>? StateChanged;
        public event Action<MotorRealtimeData>? DataUpdated;

        public int SetPositionCallCount { get; private set; }

        public Task<bool> ConfigureTpdoAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> ClearPdoConfigAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> EnableAsync(CancellationToken ct = default)
        {
            State = Cia402State.OperationEnabled;
            StateChanged?.Invoke(State);
            return Task.FromResult(true);
        }
        public Task<bool> DisableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> FaultResetAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> QuickStopAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> WriteControlWordAsync(ushort controlWord, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetVelocityAsync(int rpm, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> StopAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetModeAsync(Cia402Mode mode, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetPositionAsync(int targetPulse, CancellationToken ct = default)
        {
            SetPositionCallCount++;
            DataUpdated?.Invoke(MotorRealtimeData.Empty with { UserPosition = targetPulse });
            return Task.FromResult(true);
        }
        public Task<bool> SetProfileVelocityAsync(int rpm, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetProfileAccelAsync(int ms, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetProfileDecelAsync(int ms, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetTorqueAsync(int torque01Pct, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetTorqueMaxSpeedAsync(int rpm, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetTorqueRampAsync(int ms, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetVelocityAccelAsync(int ms, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetVelocityDecelAsync(int ms, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HomingBlockingAsync(int timeoutSeconds, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HomingSetCurrentAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> SetHomingParam2034Async(int value, CancellationToken ct = default) => Task.FromResult(true);
        public Task<string> ReadFirmwareVersionAsync(CancellationToken ct = default) => Task.FromResult("test");
    }
}

