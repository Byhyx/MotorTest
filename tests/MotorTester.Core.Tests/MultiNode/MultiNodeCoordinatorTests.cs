using MotorTester.Core.Abstractions;
using MotorTester.Core.MultiNode;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.MultiNode;

public class MultiNodeCoordinatorTests
{
    [Fact]
    public async Task StartPositionSequence_ShouldFinish_WhenControllerPublishesPosition()
    {
        var latestPosition = new Dictionary<byte, int> { [0x01] = 0 };
        var motor = new FakeMotorController(latestPosition, 0x01);
        var factory = new FakeMotorControllerFactory(motor);
        var sdo = new FakeSdoClient(latestPosition);
        using var coordinator = new MultiNodeCoordinator(factory, sdo);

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

    private sealed class FakeSdoClient : ISdoClient
    {
        private readonly Dictionary<byte, int> _positions;

        public FakeSdoClient(Dictionary<byte, int> positions)
        {
            _positions = positions;
        }

        public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default)
            => ReadAsync(nodeId, address, SdoRequestOptions.Default, ct);

        public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct = default)
        {
            if (address.Index == 0x6064 && address.SubIndex == 0 && _positions.TryGetValue(nodeId, out var value))
                return Task.FromResult(SdoResult.Ok(BitConverter.GetBytes(value)));

            return Task.FromResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
        }

        public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default)
            => Task.FromResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));

        public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct = default)
            => Task.FromResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
    }

    private sealed class FakeMotorController : IMotorController
    {
        private readonly Dictionary<byte, int> _positions;
        private readonly byte _nodeId;

        public FakeMotorController(Dictionary<byte, int> positions, byte nodeId)
        {
            _positions = positions;
            _nodeId = nodeId;
        }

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
            _positions[_nodeId] = targetPulse;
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
        public Task<int?> ReadVelocityAccelAsync(CancellationToken ct = default) => Task.FromResult<int?>(null);
        public Task<int?> ReadVelocityDecelAsync(CancellationToken ct = default) => Task.FromResult<int?>(null);
        public Task<int?> ReadProfileAccelAsync(CancellationToken ct = default) => Task.FromResult<int?>(null);
        public Task<int?> ReadProfileDecelAsync(CancellationToken ct = default) => Task.FromResult<int?>(null);
    }
}

