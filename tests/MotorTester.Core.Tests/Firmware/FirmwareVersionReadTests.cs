using MotorTester.Core.Firmware;
using MotorTester.Core.Protocols;
using MotorTester.Core.Tests.Fakes;

namespace MotorTester.Core.Tests.Firmware;

public class FirmwareVersionReadTests
{
    [Fact]
    public async Task ReadFirmwareVersion_SendsSdoRead300B_AndParsesFourByteValue()
    {
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            if (frame.Id != 0x605u) return;
            var request = frame.ToArray();
            if (request[0] != 0x40 || request[1] != 0x0B || request[2] != 0x30) return;
            bus.SimulateReceive(new CanFrame(0x585u,
                [0x43, 0x0B, 0x30, 0x00, 0xF1, 0x37, 0x03, 0x00]));
        };

        var service = new FirmwareUpdateService(bus);

        var version = await service.ReadFirmwareVersionAsync(5);

        Assert.Equal("210929", version);
        Assert.Single(bus.SentFrames);
        Assert.Equal(0x605u, bus.SentFrames[0].Id);
        Assert.Equal(new byte[] { 0x40, 0x0B, 0x30, 0x00, 0x00, 0x00, 0x00, 0x00 },
            bus.SentFrames[0].ToArray());
    }

    [Fact]
    public async Task ReadFirmwareVersion_ReturnsNull_OnAbortResponse()
    {
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            if (frame.Id != 0x605u) return;
            bus.SimulateReceive(new CanFrame(0x585u,
                [0x80, 0x0B, 0x30, 0x00, 0x00, 0x00, 0x02, 0x06]));
        };

        var service = new FirmwareUpdateService(bus);

        var version = await service.ReadFirmwareVersionAsync(5);

        Assert.Null(version);
    }

    [Fact]
    public async Task ReadFirmwareVersion_ReturnsNull_OnTimeout()
    {
        var bus = new FakeCanBus();
        var service = new FirmwareUpdateService(bus);

        var version = await service.ReadFirmwareVersionAsync(5, timeoutMs: 20);

        Assert.Null(version);
    }
}
