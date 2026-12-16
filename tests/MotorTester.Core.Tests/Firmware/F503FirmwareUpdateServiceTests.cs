using MotorTester.Core.Firmware;
using MotorTester.Core.Models;
using MotorTester.Core.Protocols;
using MotorTester.Core.Tests.Fakes;

namespace MotorTester.Core.Tests.Firmware;

public class F503FirmwareUpdateServiceTests
{
    private const byte NodeId = 0x05;
    private const uint RequestId = 0x600u + NodeId;
    private const uint ResponseId = 0x580u + NodeId;

    private sealed class ListProgress : IProgress<int>
    {
        public List<int> Values { get; } = new();
        public void Report(int value) => Values.Add(value);
    }

    private static FirmwareUpdateService NewService(FakeCanBus bus) => new(bus)
    {
        F503StartDelay = TimeSpan.Zero,
        F503FinishResponseWait = TimeSpan.FromMilliseconds(100),
        F503SessionAttempts = 1,
        F503SessionRetryDelay = TimeSpan.Zero
    };

    private static void Echo(FakeCanBus bus, Func<CanFrame, byte[]?> responder)
    {
        bus.FrameSent += frame =>
        {
            if (frame.Id != RequestId) return;
            var response = responder(frame);
            if (response != null)
                bus.SimulateReceive(new CanFrame(ResponseId, response));
        };
    }

    [Fact]
    public async Task UpdateF503_Sends_Expected_Frame_Sequence()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame => frame.ToArray());

        var service = NewService(bus);
        var firmware = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }; // 9 字节 -> 3 个写入帧
        var progress = new ListProgress();

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, firmware, progress, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
        Assert.Equal(7, bus.SentFrames.Count); // 启动 + 握手 + 擦除 + 3 写入 + 结束

        Assert.Equal(new byte[] { 0x23, 0x01, 0x40, 0x00, 0x74, 0x6F, 0x6F, 0x62 }, bus.SentFrames[0].ToArray());
        Assert.Equal(new byte[] { 0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, bus.SentFrames[1].ToArray());
        Assert.Equal(new byte[] { 0x52, 0x00, 0x00, 0x00, 0x73, 0x61, 0x72, 0x65 }, bus.SentFrames[2].ToArray());
        Assert.Equal(new byte[] { 0x51, 0x00, 0x00, 0x00, 0x01, 0x02, 0x03, 0x04 }, bus.SentFrames[3].ToArray());
        Assert.Equal(new byte[] { 0x51, 0x04, 0x00, 0x00, 0x05, 0x06, 0x07, 0x08 }, bus.SentFrames[4].ToArray());
        Assert.Equal(new byte[] { 0x51, 0x08, 0x00, 0x00, 0x09, 0xFF, 0xFF, 0xFF }, bus.SentFrames[5].ToArray());
        Assert.Equal(new byte[] { 0x54, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, bus.SentFrames[6].ToArray());

        Assert.Equal(new[] { 0, 33, 66, 100 }, progress.Values);
    }

    [Fact]
    public async Task UpdateF503_Returns_False_When_Device_Reports_Error()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            if (request[0] == 0x52) // 擦除命令返回错误
                return new byte[] { 0x80, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00 };
            return request;
        });

        var service = NewService(bus);

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.False(success);
        // 启动 + 握手 + 擦除后失败，并发送 NMT 复位 + 结束烧写命令让 Bootloader 退出
        Assert.Equal(5, bus.SentFrames.Count);
        Assert.Equal(0x000u, bus.SentFrames[3].Id);
        Assert.Equal(new byte[] { 0x81, NodeId }, bus.SentFrames[3].ToArray());
        Assert.Equal(0x600u + NodeId, bus.SentFrames[4].Id);
        Assert.Equal(0x54, bus.SentFrames[4].GetByte(0));
    }

    [Fact]
    public async Task UpdateF503_Resends_Block_When_Echo_Is_Lost()
    {
        var bus = new FakeCanBus();
        var dropped = false;
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            // 偏移 0x04 的写入帧首次回显丢失
            if (request[0] == 0x51 && request[1] == 0x04 && !dropped)
            {
                dropped = true;
                return null;
            }
            return request;
        });

        var service = NewService(bus);
        service.F503BlockTimeoutMs = 50;

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, null,
            CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
        Assert.True(dropped);
        Assert.Equal(2, bus.SentFrames.Count(f =>
        {
            var d = f.ToArray();
            return d[0] == 0x51 && d[1] == 0x04;
        }));
    }

    [Fact]
    public async Task UpdateF503_Retries_Whole_Session_After_Erase_Error()
    {
        var bus = new FakeCanBus();
        var eraseCount = 0;
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            if (request[0] == 0x52)
            {
                eraseCount++;
                if (eraseCount == 1)
                    return [0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x06];
            }
            return request;
        });

        var service = NewService(bus);
        service.F503SessionAttempts = 2;

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
        Assert.Equal(2, eraseCount);
    }

    [Fact]
    public async Task UpdateF503_Pauses_And_Resumes_Other_Nodes()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame => frame.ToArray());

        var service = NewService(bus);
        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero,
            pauseNodeIds: [7, 9]);

        Assert.True(success);
        // NMT Stop 暂停其它节点，NMT Start 恢复
        Assert.Contains(bus.SentFrames, f => f.Id == 0x000u && f.GetByte(0) == 0x02 && f.GetByte(1) == 7);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x000u && f.GetByte(0) == 0x02 && f.GetByte(1) == 9);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x000u && f.GetByte(0) == 0x01 && f.GetByte(1) == 7);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x000u && f.GetByte(0) == 0x01 && f.GetByte(1) == 9);
    }

    [Fact]
    public async Task Broadcast_Upgrade_Starts_All_Apps_Then_Flashes_Once()
    {
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            // Bootloader（2 号）回显所有命令；应用站号只接受启动命令，不回显
            if (frame.Id == 0x602u)
                bus.SimulateReceive(new CanFrame(0x582, frame.ToArray()));
        };

        var service = NewService(bus);
        var firmware = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }; // 2 个写入帧

        var upgraded = await service.UpdateF503FirmwareBroadcastAsync(
            [1, 4, 5], firmware, null, CancellationToken.None, TimeSpan.Zero,
            bootloaderNodeId: 2);

        Assert.Equal(3, upgraded);
        // 三台应用都收到启动命令
        Assert.Contains(bus.SentFrames, f => f.Id == 0x601u && f.GetByte(0) == 0x23);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x604u && f.GetByte(0) == 0x23);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x605u && f.GetByte(0) == 0x23);
        // 擦除/写入只广播一次（不是 3 倍）
        Assert.Equal(1, bus.SentFrames.Count(f => f.Id == 0x602u && f.GetByte(0) == 0x52));
        Assert.Equal(2, bus.SentFrames.Count(f => f.Id == 0x602u && f.GetByte(0) == 0x51));
    }

    [Fact]
    public async Task TryExitBootloader_Sends_NmtReset_And_Finish()
    {
        var bus = new FakeCanBus();
        var service = new FirmwareUpdateService(bus);
        var activeConfig = new CanBusConfig { BaudRate = BaudRate.Baud1000K };

        var ok = await service.TryExitBootloaderAsync(2, BaudRate.Baud500K, activeConfig);

        Assert.True(ok);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x000u && f.GetByte(1) == 2);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x602u && f.GetByte(0) == 0x54);
    }

    [Fact]
    public async Task ScanNodes_Detects_Sdo_Responses_And_Heartbeats()
    {
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            if (frame.Id is < 0x601u or > 0x67Fu) return;
            var id = (byte)(frame.Id - 0x600u);
            if (id == 3)
                bus.SimulateReceive(new CanFrame(0x583, [0x43, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00]));
        };

        var service = new FirmwareUpdateService(bus);
        var scanTask = service.ScanNodesAsync(200);
        await Task.Delay(50);
        bus.SimulateReceive(new CanFrame(0x705, [0x7F])); // 节点 5 的心跳

        var ids = await scanTask;

        Assert.Contains((byte)3, ids);
        Assert.Contains((byte)5, ids);
    }

    [Fact]
    public async Task UpdateF503_Start_Goes_To_AppId_And_Handshake_To_BootloaderId()
    {
        // 应用在站号 8，Bootloader 固定站号 2：启动命令发 0x608，后续命令发 0x602
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            if (frame.Id == 0x608)
            {
                bus.SimulateReceive(new CanFrame(0x588, [0x60, 0x01, 0x40, 0x00, 0x00, 0x00, 0x00, 0x00]));
                return;
            }
            if (frame.Id == 0x602)
                bus.SimulateReceive(new CanFrame(0x582, frame.ToArray()));
        };

        var service = NewService(bus);

        var success = await service.UpdateF503FirmwareAsync(
            8, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero,
            bootloaderNodeId: 2);

        Assert.True(success);
        Assert.Contains(bus.SentFrames, f => f.Id == 0x608); // 启动命令发到应用站号
        Assert.Contains(bus.SentFrames, f => f.Id == 0x602); // 握手发到 Bootloader 站号
    }

    [Fact]
    public async Task UpdateF503_Retries_Handshake_After_Device_Abort()
    {
        // 设备跳转 Bootloader 期间返回 SDO abort（1000K 下更易出现），应重试握手而不是直接失败
        var bus = new FakeCanBus();
        var handshakeCount = 0;
        var abortCount = 0;
        bus.FrameSent += frame =>
        {
            if (frame.Id != RequestId) return;
            var request = frame.ToArray();
            byte[]? response;
            if (request[0] == 0x30)
            {
                handshakeCount++;
                if (handshakeCount <= 2)
                {
                    abortCount++;
                    response = [0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x06];
                }
                else
                {
                    response = request;
                }
            }
            else
            {
                response = request;
            }
            Task.Run(() => bus.SimulateReceive(new CanFrame(ResponseId, response)));
        };

        var service = NewService(bus);
        service.F503HandshakeRetryDelay = TimeSpan.Zero;

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
        Assert.Equal(2, abortCount);
        Assert.True(handshakeCount >= 3);
    }

    [Fact]
    public async Task UpdateF503_Tolerates_Transient_Write_Abort()
    {
        // 高速下写入帧可能收到偶发 abort，应降窗重发而不是立即判定失败
        var bus = new FakeCanBus();
        var aborted = false;
        bus.FrameSent += frame =>
        {
            if (frame.Id != RequestId) return;
            var request = frame.ToArray();
            byte[]? response = request;
            if (request[0] == 0x51 && !aborted)
            {
                aborted = true;
                response = [0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x06];
            }
            Task.Run(() => bus.SimulateReceive(new CanFrame(ResponseId, response)));
        };

        var service = NewService(bus);
        service.F503BlockTimeoutMs = 50;

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
        Assert.True(aborted);
    }

    [Fact]
    public async Task UpdateF503_Succeeds_When_Finish_Command_Gets_No_Response()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            return request[0] == 0x54 ? null : request; // 结束命令后设备重启，无应答
        });

        var service = NewService(bus);

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
    }

    [Fact]
    public async Task UpdateF503_Succeeds_When_Finish_Command_Gets_NonEcho_Response()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            // 结束命令返回非回显的标准 SDO 应答，也应视为成功
            return request[0] == 0x54 ? new byte[] { 0x60, 0x54, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 } : request;
        });

        var service = NewService(bus);

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.True(success);
    }

    [Fact]
    public async Task UpdateF503_Returns_False_When_Finish_Command_Reports_Error()
    {
        var bus = new FakeCanBus();
        Echo(bus, frame =>
        {
            var request = frame.ToArray();
            return request[0] == 0x54
                ? new byte[] { 0x80, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00 }
                : request;
        });

        var service = NewService(bus);

        var success = await service.UpdateF503FirmwareAsync(
            NodeId, new byte[] { 1, 2, 3, 4 }, null, CancellationToken.None, TimeSpan.Zero);

        Assert.False(success);
    }

    [Fact]
    public async Task UpdateF503_Supports_Multiple_Nodes_Concurrently()
    {
        var bus = new FakeCanBus();
        bus.FrameSent += frame =>
        {
            if (frame.Id < 0x600u || frame.Id > 0x67Fu) return;
            var nodeId = (byte)(frame.Id - 0x600u);
            var request = frame.ToArray();
            // 节点 3 模拟擦除错误，节点 1 和 2 正常回显
            var response = nodeId == 3 && request[0] == 0x52
                ? new byte[] { 0x80, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00 }
                : request;
            Task.Run(() => bus.SimulateReceive(new CanFrame(0x580u + nodeId, response)));
        };

        var service = NewService(bus);
        var firmware = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        var p1 = new ListProgress();
        var p2 = new ListProgress();

        var tasks = new[]
        {
            service.UpdateF503FirmwareAsync(1, firmware, p1, CancellationToken.None, TimeSpan.Zero),
            service.UpdateF503FirmwareAsync(2, firmware, p2, CancellationToken.None, TimeSpan.Zero),
            service.UpdateF503FirmwareAsync(3, firmware, null, CancellationToken.None, TimeSpan.Zero)
        };

        var results = await Task.WhenAll(tasks);

        Assert.True(results[0]);
        Assert.True(results[1]);
        Assert.False(results[2]);
        Assert.Equal(100, p1.Values.Last());
        Assert.Equal(100, p2.Values.Last());
    }
}
