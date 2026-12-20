using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Firmware;

public class FirmwareUpdateService
{
    private readonly ICanBus _canBus;
    private readonly ConcurrentDictionary<byte, Action<CanFrame>> _nodeHandlers = new();

    public FirmwareUpdateService(ICanBus canBus)
    {
        _canBus = canBus;
        _canBus.FrameReceived += OnFrameReceived;
    }

    private void OnFrameReceived(CanFrame frame)
    {
        if (frame.Id < 0x580u || frame.Id > 0x5FFu) return;
        var nodeId = (byte)(frame.Id - 0x580u);
        if (_nodeHandlers.TryGetValue(nodeId, out var handler))
            handler(frame);
    }

    /// <summary>
    /// 扫描当前总线上的节点：向 1~127 发送 SDO 读取 0x1000 请求，并收集
    /// SDO 应答（0x580+id）与心跳（0x700+id）。用于站号非默认值的设备升级。
    /// </summary>
    public async Task<IReadOnlyList<byte>> ScanNodesAsync(int timeoutMs = 700, CancellationToken ct = default)
    {
        var found = new ConcurrentDictionary<byte, bool>();

        void OnScanFrame(CanFrame frame)
        {
            if (frame.Id is >= 0x700u and <= 0x77Fu)
            {
                found.TryAdd((byte)(frame.Id - 0x700u), true);
                return;
            }

            if (frame.Id is < 0x580u or > 0x5FFu || frame.DataLength < 1)
                return;

            var cmd = frame.GetByte(0);
            // SDO 上传应答(0x40~0x4F) 或 中止(0x80) 都说明该节点存在
            if (cmd == 0x80 || (cmd & 0xE0) == 0x40)
                found.TryAdd((byte)(frame.Id - 0x580u), true);
        }

        _canBus.FrameReceived += OnScanFrame;
        try
        {
            var readDeviceType = new byte[] { 0x40, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00 };
            for (byte id = 1; id <= 127; id++)
            {
                ct.ThrowIfCancellationRequested();
                _canBus.Send(new CanFrame(0x600u + id, readDeviceType));
            }

            await Task.Delay(timeoutMs, ct);
        }
        finally
        {
            _canBus.FrameReceived -= OnScanFrame;
        }

        return found.Keys.OrderBy(x => x).ToList();
    }

    /// <summary>
    /// 读取应用固件版本：SDO 读取 0x300B:00，返回十进制版本号。
    /// 设备可能返回 1/2/4 字节整型；超时、中止或格式不匹配时返回 null。
    /// </summary>
    public async Task<string?> ReadFirmwareVersionAsync(byte nodeId, int timeoutMs = 1000, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);

        _nodeHandlers[nodeId] = frame =>
        {
            var data = frame.ToArray();
            if (data.Length < 4 || data[1] != 0x0B || data[2] != 0x30) return;

            var cmd = data[0];
            if (cmd == 0x80)
            {
                tcs.TrySetResult(null);
                return;
            }
            if ((cmd & 0xE0) == 0x40)
                tcs.TrySetResult(data);
        };

        try
        {
            var request = new byte[] { 0x40, 0x0B, 0x30, 0x00, 0x00, 0x00, 0x00, 0x00 };
            _canBus.Send(new CanFrame(0x600u + nodeId, request));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            byte[]? response;
            try
            {
                response = await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }

            if (response is null)
                return null;

            var unusedBytes = (response[0] >> 2) & 0x03;
            var byteCount = Math.Clamp(4 - unusedBytes, 1, 4);
            uint value = 0;
            for (int i = 0; i < byteCount && 4 + i < response.Length; i++)
                value |= (uint)response[4 + i] << (8 * i);

            return value.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _nodeHandlers.TryRemove(nodeId, out _);
        }
    }

    public async Task<bool> UpdateFirmwareAsync(byte nodeId, byte[] firmwareData, IProgress<int>? progress, CancellationToken ct)
    {
        var fileSize = (uint)firmwareData.Length;
        var crc = CalculateCrc16(firmwareData);

        // Step 1: Send file size
        var sizeResp = await SendStandardAndWaitAsync(nodeId, 0x01, BitConverter.GetBytes(fileSize), ct);
        if (sizeResp == null || !VerifyResponse(sizeResp, 0x01) || BitConverter.ToUInt32(sizeResp, 4) != fileSize) return false;

        // Step 2: Send data in 4-byte chunks
        var totalChunks = (fileSize + 3) / 4;
        var lastPercent = -1;
        var chunk = new byte[4];
        for (uint i = 0; i < totalChunks; i++)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(chunk);
            var remaining = (int)Math.Min(4, fileSize - i * 4);
            Array.Copy(firmwareData, i * 4, chunk, 0, remaining);

            var countResp = await SendStandardAndWaitAsync(nodeId, 0x02, chunk, ct);
            if (countResp == null || !VerifyResponse(countResp, 0x02) || BitConverter.ToUInt32(countResp, 4) != i + 1) return false;

            var percent = (int)((i + 1) * 100L / totalChunks);
            if (percent != lastPercent)
            {
                lastPercent = percent;
                progress?.Report(percent);
            }
        }

        // Step 3: Send CRC
        var crcBytes = new byte[4];
        BitConverter.GetBytes(crc).CopyTo(crcBytes, 0);
        var crcResp = await SendStandardAndWaitAsync(nodeId, 0x03, crcBytes, ct);
        return crcResp != null && VerifyResponse(crcResp, 0x03) && BitConverter.ToUInt16(crcResp, 4) == crc;
    }

    // F503 烧写协议（详见 docs 程序烧写说明）：
    // 1. SDO 向 0x4001-sub0 写入 "boot" 启动烧写
    // 2. 发送握手帧确认启动成功
    // 3. 发送擦除 FLASH 命令，等待 2 秒以上
    // 4. 按偏移地址逐 4 字节写入 FLASH
    // 5. 发送结束烧写命令
    private static readonly byte[] F503StartCommand = [0x23, 0x01, 0x40, 0x00, 0x74, 0x6F, 0x6F, 0x62];
    private static readonly byte[] F503HandshakeCommand = [0x30, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] F503EraseCommand = [0x52, 0x00, 0x00, 0x00, 0x73, 0x61, 0x72, 0x65];
    private static readonly byte[] F503FinishCommand = [0x54, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    internal TimeSpan F503StartDelay { get; set; } = TimeSpan.FromMilliseconds(200);
    internal TimeSpan F503FinishResponseWait { get; set; } = TimeSpan.FromMilliseconds(600);

    // 擦除可能持续较长时间（慢速 FLASH 可能超过 30 秒）；只发送一次并长时间等待，避免重发打断擦除
    internal TimeSpan F503EraseResponseWait { get; set; } = TimeSpan.FromSeconds(90);

    // 握手成功设备刚进入 Bootloader 擦除就绪状态，稍作等待再发送擦除命令
    internal TimeSpan F503HandshakeToEraseDelay { get; set; } = TimeSpan.FromMilliseconds(80);

    // 握手阶段：设备从应用跳转到 Bootloader 需要时间，期间可能返回 SDO abort 或超时，
    // 必须重试并周期性重发启动命令，不能把 abort 直接当作最终失败。
    internal int F503StartAttempts { get; set; } = 3;
    internal int F503HandshakeAttempts { get; set; } = 10;
    internal int F503HandshakeTimeoutMs { get; set; } = 600;
    internal TimeSpan F503HandshakeRetryDelay { get; set; } = TimeSpan.FromMilliseconds(80);

    // 写入窗口：同时在途的写入帧数。起始值较小以适应 1000K 下设备接收缓冲，
    // 连续成功后再自适应放大；超时则批量重发并把窗口减半。
    internal int F503WriteWindow { get; set; } = 8;
    internal int F503WriteWindowMax { get; set; } = 48;
    internal int F503BlockTimeoutMs { get; set; } = 300;
    internal int F503BlockMaxAttempts { get; set; } = 5;
    internal int F503MaxWriteErrors { get; set; } = 3;

    // 整台设备失败后自动清理并重试的次数（应对残留 Bootloader / 总线干扰）
    internal int F503SessionAttempts { get; set; } = 2;
    internal TimeSpan F503SessionRetryDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <param name="bootloaderNodeId">
    /// Bootloader 通信站号；null/0 表示跟随应用站号。部分驱动器 Bootloader 使用固定站号（如 2）。
    /// 启动命令始终发送到应用站号，握手/擦除/写入/结束使用该站号。
    /// </param>
    /// <param name="bootloaderBaudRate">
    /// Bootloader 通信波特率；null 表示与当前连接一致。与当前不一致时，启动命令发出后自动切换适配器波特率，结束后恢复。
    /// </param>
    /// <param name="activeBusConfig">当前连接配置，用于波特率切换与恢复。</param>
    /// <param name="pauseNodeIds">
    /// 除目标外其它已知节点的站号。Bootloader 阶段前发送 NMT Stop 暂停其心跳/PDO，
    /// 避免其它应用在其它波特率上持续发送造成总线冲突；结束后 NMT Start 恢复。
    /// </param>
    public async Task<bool> UpdateF503FirmwareAsync(
        byte nodeId, byte[] firmwareData, IProgress<int>? progress, CancellationToken ct = default,
        TimeSpan? eraseWait = null, Action<string>? trace = null,
        byte? bootloaderNodeId = null, BaudRate? bootloaderBaudRate = null,
        CanBusConfig? activeBusConfig = null, IReadOnlyList<byte>? pauseNodeIds = null)
    {
        for (var attempt = 1; attempt <= F503SessionAttempts; attempt++)
        {
            var attemptStart = Stopwatch.GetTimestamp();
            trace?.Invoke($"[Node {nodeId}] 升级流程尝试 {attempt}/{F503SessionAttempts}");
            progress?.Report(0);

            var outcome = await RunF503SessionAsync(nodeId, firmwareData, progress, ct, eraseWait, trace,
                    bootloaderNodeId, bootloaderBaudRate, activeBusConfig, pauseNodeIds);
            if (outcome == F503SessionOutcome.Success)
            {
                trace?.Invoke($"[Node {nodeId}] 升级流程成功（第 {attempt} 次尝试，耗时 {Stopwatch.GetElapsedTime(attemptStart).TotalSeconds:F1}s）");
                return true;
            }

            trace?.Invoke($"[Node {nodeId}] 升级流程失败（第 {attempt} 次尝试，耗时 {Stopwatch.GetElapsedTime(attemptStart).TotalSeconds:F1}s）");

            if (outcome == F503SessionOutcome.EraseTimeout)
            {
                // 擦除期间复位/重试会打断设备擦除，交给用户等待后重新发起
                trace?.Invoke($"[Node {nodeId}] 擦除应答超时，设备可能仍在擦除，跳过自动重试以避免打断擦除");
                return false;
            }

            if (attempt < F503SessionAttempts)
            {
                trace?.Invoke($"[Node {nodeId}] 本次流程失败，清理后自动重试");
                try { await Task.Delay(F503SessionRetryDelay, ct); }
                catch (OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
            }
        }

        return false;
    }

    private enum F503SessionOutcome { Success, Failed, EraseTimeout }

    private async Task<F503SessionOutcome> RunF503SessionAsync(
        byte nodeId, byte[] firmwareData, IProgress<int>? progress, CancellationToken ct,
        TimeSpan? eraseWait, Action<string>? trace,
        byte? bootloaderNodeId, BaudRate? bootloaderBaudRate,
        CanBusConfig? activeBusConfig, IReadOnlyList<byte>? pauseNodeIds)
    {
        var transferNodeId = bootloaderNodeId is > 0 ? bootloaderNodeId.Value : nodeId;
        var switchBaud = bootloaderBaudRate.HasValue && activeBusConfig is not null
                         && bootloaderBaudRate.Value != activeBusConfig.BaudRate;

        trace?.Invoke($"[Node {nodeId}] 会话开始：固件={firmwareData.Length}字节/{((firmwareData.Length + 3) / 4)}帧，" +
                      $"应用站号=0x{nodeId:X2}，Bootloader站号=0x{transferNodeId:X2}，切换波特率={switchBaud}，" +
                      $"应用波特率={activeBusConfig?.BaudRate.ToString() ?? "未知"}，Bootloader波特率={bootloaderBaudRate?.ToString() ?? "跟随当前"}，" +
                      $"暂停其它节点=[{string.Join(",", pauseNodeIds ?? [])}]");

        // 0. 预清理：Bootloader 波特率与应用不同时，先切到 Bootloader 波特率，
        //    复位可能残留在 2 号的 Bootloader（上一台设备失败/完成后未退出），
        //    再切回应用波特率发送启动命令。
        if (switchBaud && bootloaderBaudRate is { } cleanBaud && activeBusConfig is { } appConfig)
        {
            var cleanStart = Stopwatch.GetTimestamp();
            try
            {
                trace?.Invoke($"[Node {nodeId}] 清理残留 Bootloader（{transferNodeId} 号 @ {cleanBaud}）");
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = appConfig.DeviceIndex,
                    Channel = appConfig.Channel,
                    BaudRate = cleanBaud,
                    ListenOnly = false
                });
                // 先 NMT 复位，再发送结束烧写命令，迫使残留在 Bootloader 的设备退出
                _canBus.Send(new CanFrame(0x000u, [0x81, transferNodeId]));
                await Task.Delay(100, ct);
                _canBus.Send(new CanFrame(0x600u + transferNodeId, F503FinishCommand));
                await Task.Delay(200, ct);
                await _canBus.OpenAsync(appConfig);
                await Task.Delay(80, ct);
                trace?.Invoke($"[Node {nodeId}] 预清理完成，耗时 {Stopwatch.GetElapsedTime(cleanStart).TotalMilliseconds:F0}ms");
            }
            catch (Exception ex)
            {
                trace?.Invoke($"[Node {nodeId}] 预清理 Bootloader 失败: {ex.Message}");
            }
        }

        // 1. 启动烧写（始终发送到应用站号/应用波特率），并记录设备应答
        trace?.Invoke($"[Node {nodeId}] [1/5] 发送启动烧写命令（应用站号 {nodeId}）");
        var startStart = Stopwatch.GetTimestamp();
        var startResponse = await SendF503StartAndListenAsync(nodeId, ct, trace);
        var startElapsedMs = Stopwatch.GetElapsedTime(startStart).TotalMilliseconds;
        if (startResponse is not null)
            trace?.Invoke($"[Node {nodeId}] 启动命令应答: {FormatHex(startResponse)}（耗时 {startElapsedMs:F0}ms）");
        else
            trace?.Invoke($"[Node {nodeId}] 启动命令无应答（等待 {startElapsedMs:F0}ms，设备可能已进入 Bootloader）");

        // 暂停其它节点：避免其心跳/PDO 在原波特率上干扰 Bootloader 阶段的通信
        var pausedOthers = pauseNodeIds is { Count: > 0 };
        if (pausedOthers)
        {
            foreach (var id in pauseNodeIds!)
                _canBus.Send(new CanFrame(0x000u, [0x02, id]));
            await Task.Delay(100, ct);
            trace?.Invoke($"[Node {nodeId}] 已暂停其它节点报文: {string.Join(",", pauseNodeIds!)}");
        }

        var switchedBaud = false;
        var succeeded = false;
        var eraseTimedOut = false;
        try
        {
            if (switchBaud && bootloaderBaudRate is { } targetBaudRate && activeBusConfig is { } targetConfig)
            {
                trace?.Invoke($"[Node {nodeId}] 切换 CAN 波特率到 {targetBaudRate}（Bootloader）");
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = targetConfig.DeviceIndex,
                    Channel = targetConfig.Channel,
                    BaudRate = targetBaudRate,
                    ListenOnly = false
                });
                switchedBaud = true;
                await Task.Delay(80, ct);
            }

            // 2. 握手确认（使用 Bootloader 站号）
            if (!await HandshakeF503Async(transferNodeId, ct, trace)) return F503SessionOutcome.Failed;

            // 3. 擦除 FLASH：只发送一次，最长等待 90 秒。擦除期间重发会打断设备，必须避免。
            trace?.Invoke($"[Node {transferNodeId}] [3/5] 擦除 FLASH（等待设备擦除完成，最长 {F503EraseResponseWait.TotalSeconds:F0}s）");
            if (F503HandshakeToEraseDelay > TimeSpan.Zero)
                await Task.Delay(F503HandshakeToEraseDelay, ct);
            var eraseStart = Stopwatch.GetTimestamp();
            var eraseResult = await SendF503FrameAsync(transferNodeId, F503EraseCommand,
                (int)F503EraseResponseWait.TotalMilliseconds, ct, trace);
            if (eraseResult == F503FrameResult.Error)
            {
                trace?.Invoke($"[Node {transferNodeId}] 擦除命令返回错误应答");
                return F503SessionOutcome.Failed;
            }
            if (eraseResult == F503FrameResult.Timeout)
            {
                eraseTimedOut = true;
                trace?.Invoke($"[Node {transferNodeId}] 擦除应答超时（等待 {F503EraseResponseWait.TotalSeconds:F0}s），设备可能仍在擦除，不发送 NMT 复位");
                return F503SessionOutcome.EraseTimeout;
            }
            var minEraseWait = eraseWait ?? TimeSpan.FromMilliseconds(2500);
            var remainingEraseWait = minEraseWait - Stopwatch.GetElapsedTime(eraseStart);
            if (remainingEraseWait > TimeSpan.Zero)
                await Task.Delay(remainingEraseWait, ct);
            trace?.Invoke($"[Node {transferNodeId}] 擦除完成，耗时 {Stopwatch.GetElapsedTime(eraseStart).TotalMilliseconds:F0}ms");

            // 4. 逐 4 字节写入，偏移地址从 0 开始，每条偏移增加 4
            trace?.Invoke($"[Node {transferNodeId}] [4/5] 写入 FLASH");
            if (!await WriteF503BlocksAsync(transferNodeId, firmwareData, progress, ct, trace)) return F503SessionOutcome.Failed;

            // 5. 结束烧写。部分引导程序写入完成后会立即重启或回复非标准报文，
            //    因此此处只要没有收到错误应答即视为成功（无应答也视为成功）。
            trace?.Invoke($"[Node {transferNodeId}] [5/5] 结束烧写");
            var finishStart = Stopwatch.GetTimestamp();
            succeeded = await SendF503AndWaitEchoAsync(transferNodeId, F503FinishCommand, (int)F503FinishResponseWait.TotalMilliseconds, 0, ct, trace,
                acceptAnyResponse: true, noResponseIsSuccess: true);
            trace?.Invoke($"[Node {transferNodeId}] 结束烧写{(succeeded ? "成功" : "失败")}，耗时 {Stopwatch.GetElapsedTime(finishStart).TotalMilliseconds:F0}ms");
            return succeeded ? F503SessionOutcome.Success : F503SessionOutcome.Failed;
        }
        finally
        {
            // 失败时总是复位；成功时若 Bootloader 波特率与应用不同（此时总线上只有 Bootloader）
            // 也复位，确保设备退出 2 号 Bootloader，避免影响下一台设备升级。
            // 擦除超时例外：设备可能仍在擦除，此时复位会打断擦除。
            if (!eraseTimedOut && (!succeeded || switchedBaud))
            {
                try
                {
                    trace?.Invoke($"[Node {transferNodeId}] 发送 NMT 复位 / 结束烧写以退出 Bootloader");
                    _canBus.Send(new CanFrame(0x000u, [0x81, transferNodeId]));
                    await Task.Delay(100, CancellationToken.None);
                    _canBus.Send(new CanFrame(0x600u + transferNodeId, F503FinishCommand));
                    await Task.Delay(150, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    trace?.Invoke($"[Node {transferNodeId}] NMT 复位失败: {ex.Message}");
                }
            }

            if (switchedBaud && activeBusConfig is { } restoreConfig)
            {
                try
                {
                    trace?.Invoke($"[Node {nodeId}] 恢复 CAN 波特率到 {restoreConfig.BaudRate}");
                    await _canBus.OpenAsync(restoreConfig);
                }
                catch (Exception ex)
                {
                    trace?.Invoke($"[Node {nodeId}] 恢复 CAN 波特率失败: {ex.Message}");
                }
            }

            // 恢复被暂停的其它节点（此时已回到应用波特率）
            if (pausedOthers)
            {
                try
                {
                    foreach (var id in pauseNodeIds!)
                        _canBus.Send(new CanFrame(0x000u, [0x01, id]));
                    await Task.Delay(100, CancellationToken.None);
                    trace?.Invoke($"[Node {nodeId}] 已恢复其它节点报文: {string.Join(",", pauseNodeIds!)}");
                }
                catch (Exception ex)
                {
                    trace?.Invoke($"[Node {nodeId}] 恢复其它节点失败: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 广播升级：当所有驱动器的 Bootloader 共用同一站号/波特率时，
    /// 先把各应用逐个切入 Bootloader，然后擦除/写入/结束命令只发送一次，
    /// 所有 Bootloader 同步执行，多轴总耗时接近单轴。
    /// 返回成功进入并完成升级的轴数；0 表示失败。
    /// </summary>
    public async Task<int> UpdateF503FirmwareBroadcastAsync(
        IReadOnlyList<byte> appNodeIds, byte[] firmwareData, IProgress<int>? progress, CancellationToken ct = default,
        TimeSpan? eraseWait = null, Action<string>? trace = null,
        byte? bootloaderNodeId = null, BaudRate? bootloaderBaudRate = null,
        CanBusConfig? activeBusConfig = null, IReadOnlyList<byte>? pauseNodeIds = null)
    {
        if (appNodeIds.Count == 0) return 0;

        var transferNodeId = bootloaderNodeId is > 0 ? bootloaderNodeId.Value : appNodeIds[0];
        var switchBaud = bootloaderBaudRate.HasValue && activeBusConfig is not null
                         && bootloaderBaudRate.Value != activeBusConfig.BaudRate;

        // 0. 预清理残留 Bootloader
        if (switchBaud && bootloaderBaudRate is { } cleanBaud && activeBusConfig is { } appConfig)
        {
            try
            {
                trace?.Invoke($"清理残留 Bootloader（{transferNodeId} 号 @ {cleanBaud}）");
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = appConfig.DeviceIndex,
                    Channel = appConfig.Channel,
                    BaudRate = cleanBaud,
                    ListenOnly = false
                });
                _canBus.Send(new CanFrame(0x000u, [0x81, transferNodeId]));
                await Task.Delay(100, ct);
                _canBus.Send(new CanFrame(0x600u + transferNodeId, F503FinishCommand));
                await Task.Delay(200, ct);
                await _canBus.OpenAsync(appConfig);
                await Task.Delay(80, ct);
            }
            catch (Exception ex)
            {
                trace?.Invoke($"预清理 Bootloader 失败: {ex.Message}");
            }
        }

        // 1. 逐个应用发送启动命令，使其进入 Bootloader
        trace?.Invoke($"[广播] [1/5] 向 {appNodeIds.Count} 个应用发送启动烧写命令: {string.Join(",", appNodeIds)}");
        foreach (var appId in appNodeIds)
            _canBus.Send(new CanFrame(0x600u + appId, F503StartCommand));
        await Task.Delay(F503StartDelay, ct);

        var pausedOthers = pauseNodeIds is { Count: > 0 };
        if (pausedOthers)
        {
            foreach (var id in pauseNodeIds!)
                _canBus.Send(new CanFrame(0x000u, [0x02, id]));
            await Task.Delay(100, ct);
            trace?.Invoke($"[广播] 已暂停其它节点报文: {string.Join(",", pauseNodeIds!)}");
        }

        var switchedBaud = false;
        var succeeded = false;
        try
        {
            if (switchBaud && bootloaderBaudRate is { } targetBaudRate && activeBusConfig is { } targetConfig)
            {
                trace?.Invoke($"[广播] 切换 CAN 波特率到 {targetBaudRate}（Bootloader）");
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = targetConfig.DeviceIndex,
                    Channel = targetConfig.Channel,
                    BaudRate = targetBaudRate,
                    ListenOnly = false
                });
                switchedBaud = true;
                await Task.Delay(150, ct);
            }

            // 2. 握手（广播：任一同站号 Bootloader 回显即可）
            if (!await HandshakeF503Async(transferNodeId, ct, trace)) return 0;

            // 3. 广播擦除：所有在 Bootloader 的设备同时擦除
            trace?.Invoke($"[广播] [3/5] 擦除 FLASH（{appNodeIds.Count} 轴同步，等待擦除完成，最长 {F503EraseResponseWait.TotalSeconds:F0}s）");
            if (F503HandshakeToEraseDelay > TimeSpan.Zero)
                await Task.Delay(F503HandshakeToEraseDelay, ct);
            var eraseStart = Stopwatch.GetTimestamp();
            if (!await SendF503AndWaitEchoAsync(transferNodeId, F503EraseCommand,
                    (int)F503EraseResponseWait.TotalMilliseconds, 0, ct, trace))
                return 0;
            var minEraseWait = eraseWait ?? TimeSpan.FromMilliseconds(2500);
            var remainingEraseWait = minEraseWait - Stopwatch.GetElapsedTime(eraseStart);
            if (remainingEraseWait > TimeSpan.Zero)
                await Task.Delay(remainingEraseWait, ct);
            // 广播擦除各设备完成时刻略有差异，额外留出余量再开始写入
            await Task.Delay(500, ct);

            // 4. 广播写入：每条写入命令由所有 Bootloader 同步执行
            trace?.Invoke($"[广播] [4/5] 写入 FLASH（{appNodeIds.Count} 轴同步）");
            if (!await WriteF503BlocksAsync(transferNodeId, firmwareData, progress, ct, trace)) return 0;

            // 5. 广播结束烧写
            trace?.Invoke($"[广播] [5/5] 结束烧写");
            succeeded = await SendF503AndWaitEchoAsync(transferNodeId, F503FinishCommand,
                (int)F503FinishResponseWait.TotalMilliseconds, 0, ct, trace,
                acceptAnyResponse: true, noResponseIsSuccess: true);
            return succeeded ? appNodeIds.Count : 0;
        }
        finally
        {
            if (!succeeded || switchedBaud)
            {
                try
                {
                    _canBus.Send(new CanFrame(0x000u, [0x81, transferNodeId]));
                    await Task.Delay(100, CancellationToken.None);
                    _canBus.Send(new CanFrame(0x600u + transferNodeId, F503FinishCommand));
                    await Task.Delay(300, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    trace?.Invoke($"[广播] NMT 复位失败: {ex.Message}");
                }
            }

            if (switchedBaud && activeBusConfig is { } restoreConfig)
            {
                try { await _canBus.OpenAsync(restoreConfig); }
                catch (Exception ex) { trace?.Invoke($"恢复 CAN 波特率失败: {ex.Message}"); }
            }

            if (pausedOthers)
            {
                try
                {
                    foreach (var id in pauseNodeIds!)
                        _canBus.Send(new CanFrame(0x000u, [0x01, id]));
                    await Task.Delay(100, CancellationToken.None);
                    trace?.Invoke($"[广播] 已恢复其它节点报文: {string.Join(",", pauseNodeIds!)}");
                }
                catch (Exception ex)
                {
                    trace?.Invoke($"[广播] 恢复其它节点失败: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 尝试让停留在 Bootloader 的设备退出：切到 Bootloader 波特率，
    /// 发送 NMT 复位 + 结束烧写命令，然后恢复应用波特率。
    /// </summary>
    public async Task<bool> TryExitBootloaderAsync(
        byte bootloaderNodeId, BaudRate? bootloaderBaudRate, CanBusConfig activeConfig,
        Action<string>? trace = null, CancellationToken ct = default)
    {
        var switchBaud = bootloaderBaudRate.HasValue && bootloaderBaudRate.Value != activeConfig.BaudRate;
        var switched = false;
        try
        {
            if (switchBaud)
            {
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = activeConfig.DeviceIndex,
                    Channel = activeConfig.Channel,
                    BaudRate = bootloaderBaudRate!.Value,
                    ListenOnly = false
                });
                switched = true;
                await Task.Delay(150, ct);
            }

            trace?.Invoke($"[Bootloader {bootloaderNodeId}] 发送 NMT 复位 + 结束烧写命令");
            _canBus.Send(new CanFrame(0x000u, [0x81, bootloaderNodeId]));
            await Task.Delay(100, ct);
            _canBus.Send(new CanFrame(0x600u + bootloaderNodeId, F503FinishCommand));
            await Task.Delay(300, ct);
            return true;
        }
        catch (Exception ex)
        {
            trace?.Invoke($"[Bootloader {bootloaderNodeId}] 退出失败: {ex.Message}");
            return false;
        }
        finally
        {
            if (switched)
            {
                try { await _canBus.OpenAsync(activeConfig); }
                catch (Exception ex) { trace?.Invoke($"恢复 CAN 波特率失败: {ex.Message}"); }
            }
        }
    }

    /// <summary>发送启动命令，并在 F503StartDelay 内监听设备应答（用于诊断启动是否被接受）。</summary>
    private async Task<byte[]?> SendF503StartAndListenAsync(byte nodeId, CancellationToken ct, Action<string>? trace)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _nodeHandlers[nodeId] = frame => tcs.TrySetResult(frame.ToArray());

        try
        {
            trace?.Invoke($"[Node {nodeId}] TX 0x{0x600u + nodeId:X3}: {FormatHex(F503StartCommand)}");
            _canBus.Send(new CanFrame(0x600u + nodeId, F503StartCommand));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(F503StartDelay);
            try
            {
                return await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
        finally
        {
            _nodeHandlers.TryRemove(nodeId, out _);
        }
    }

    private enum F503FrameResult { Echo, Error, Timeout }

    /// <summary>
    /// 握手。设备跳转 Bootloader 过程中可能返回 SDO abort 或暂不响应，
    /// 需重试；连续失败时重新发送启动命令。
    /// </summary>
    private async Task<bool> HandshakeF503Async(byte nodeId, CancellationToken ct, Action<string>? trace)
    {
        for (var startAttempt = 0; startAttempt < F503StartAttempts; startAttempt++)
        {
            ct.ThrowIfCancellationRequested();

            if (startAttempt > 0)
            {
                // 后续轮次向握手站号再次发送启动命令（Bootloader 忽略也无副作用）
                trace?.Invoke($"[Node {nodeId}] 重新发送启动烧写命令（第 {startAttempt + 1}/{F503StartAttempts} 次）");
                _canBus.Send(new CanFrame(0x600u + nodeId, F503StartCommand));
                await Task.Delay(F503StartDelay, ct);
            }

            for (var attempt = 0; attempt < F503HandshakeAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                trace?.Invoke($"[Node {nodeId}] [2/5] 握手确认（{attempt + 1}/{F503HandshakeAttempts}）");

                var result = await SendF503FrameAsync(nodeId, F503HandshakeCommand, F503HandshakeTimeoutMs, ct, trace);
                if (result == F503FrameResult.Echo)
                {
                    trace?.Invoke($"[Node {nodeId}] 握手成功（第 {startAttempt + 1}/{F503StartAttempts} 轮，第 {attempt + 1} 次尝试）");
                    return true;
                }

                if (result == F503FrameResult.Error)
                    trace?.Invoke($"[Node {nodeId}] 握手收到错误应答，稍后重试");

                await Task.Delay(F503HandshakeRetryDelay, ct);
            }
        }

        trace?.Invoke($"[Node {nodeId}] 握手失败：设备未进入烧写模式或 Bootloader 站号/波特率不匹配");
        return false;
    }

    private sealed class F503WriteBlock
    {
        public F503WriteBlock(CanFrame frame, int index, ulong key)
        {
            Frame = frame;
            Index = index;
            Key = key;
        }

        public CanFrame Frame { get; }
        public int Index { get; }
        public ulong Key { get; }
        public int Attempts { get; set; } = 1;
        public long LastSentTimestamp { get; set; }
    }

    private static (CanFrame Frame, ulong Key) BuildF503WriteFrame(byte nodeId, byte[] firmwareData, int chunkIndex)
    {
        var offset = (uint)(chunkIndex * 4);
        var baseIdx = chunkIndex * 4;
        var remaining = firmwareData.Length - baseIdx;
        byte b0 = 0x51;
        byte b1 = (byte)(offset & 0xFF);
        byte b2 = (byte)((offset >> 8) & 0xFF);
        byte b3 = (byte)((offset >> 16) & 0xFF);
        byte b4 = firmwareData[baseIdx];
        byte b5 = remaining > 1 ? firmwareData[baseIdx + 1] : (byte)0xFF;
        byte b6 = remaining > 2 ? firmwareData[baseIdx + 2] : (byte)0xFF;
        byte b7 = remaining > 3 ? firmwareData[baseIdx + 3] : (byte)0xFF;

        Span<byte> bytes = stackalloc byte[8];
        bytes[0] = b0; bytes[1] = b1; bytes[2] = b2; bytes[3] = b3;
        bytes[4] = b4; bytes[5] = b5; bytes[6] = b6; bytes[7] = b7;

        ulong key = b0
            | ((ulong)b1 << 8)
            | ((ulong)b2 << 16)
            | ((ulong)b3 << 24)
            | ((ulong)b4 << 32)
            | ((ulong)b5 << 40)
            | ((ulong)b6 << 48)
            | ((ulong)b7 << 56);

        return (new CanFrame(0x600u + nodeId, bytes), key);
    }

    private static ulong PackFramePayload(CanFrame frame)
    {
        ulong payload = 0;
        for (var i = 0; i < frame.DataLength; i++)
            payload |= (ulong)frame.GetByte(i) << (i * 8);
        return payload;
    }

    /// <summary>
    /// 滑动窗口方式写入 FLASH：保持多个写入帧同时在途，使用无分配 ulong 键匹配回显，
    /// 超时仅重发未确认的队首帧，支持多节点同时独立运行。
    /// </summary>
    private async Task<bool> WriteF503BlocksAsync(
        byte nodeId, byte[] firmwareData, IProgress<int>? progress, CancellationToken ct, Action<string>? trace)
    {
        var totalChunks = (firmwareData.Length + 3) / 4;
        if (totalChunks == 0) return true;

        var writeStart = Stopwatch.GetTimestamp();
        var pending = new LinkedList<F503WriteBlock>();
        var pendingKeys = new HashSet<ulong>();
        var earlyEchoes = new HashSet<ulong>();
        var inbound = new ConcurrentQueue<ulong>();
        using var gate = new SemaphoreSlim(0);
        var completed = 0;
        var lastPercent = -1;
        var lastLoggedDecile = -1;
        var window = Math.Clamp(F503WriteWindow, 1, F503WriteWindowMax);
        var successStreak = 0;
        var unexpectedFrames = 0;

        trace?.Invoke($"[Node {nodeId}] 开始写入 FLASH：{totalChunks} 帧，初始窗口={window}，最大窗口={F503WriteWindowMax}");

        _nodeHandlers[nodeId] = frame =>
        {
            if (frame.DataLength < 1) return;
            var cmd = frame.GetByte(0);
            if (cmd != 0x51 && cmd != 0x80)
            {
                // 写入阶段收到非回显/非写入应答帧，记录少量原始帧便于排查
                if (unexpectedFrames++ < 20)
                    trace?.Invoke($"[Node {nodeId}] RX 0x{frame.Id:X3}: {FormatHex(frame.ToArray())}（写入阶段非预期帧）");
                return;
            }
            inbound.Enqueue(PackFramePayload(frame));
            gate.Release();
        };

        try
        {
            var nextIndex = 0;
            var writeErrors = 0;
            while (nextIndex < totalChunks || pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();

                // 尽量填满发送窗口，连续入队让 ZlgCanBus 合并批量发送
                var sendNow = Stopwatch.GetTimestamp();
                while (nextIndex < totalChunks && pending.Count < window)
                {
                    var (frame, key) = BuildF503WriteFrame(nodeId, firmwareData, nextIndex);
                    var block = new F503WriteBlock(frame, nextIndex, key)
                    {
                        LastSentTimestamp = sendNow
                    };
                    _canBus.Send(frame);
                    pending.AddLast(block);
                    pendingKeys.Add(key);
                    nextIndex++;
                }

                // 处理已收到的回显
                var acked = 0;
                var deviceError = false;
                while (inbound.TryDequeue(out var key))
                {
                    if ((key & 0xFF) == 0x80)
                    {
                        deviceError = true;
                        trace?.Invoke($"[Node {nodeId}] 设备返回错误应答: 0x{key:X16}");
                        continue;
                    }

                    if (pendingKeys.Contains(key))
                        earlyEchoes.Add(key);

                    while (pending.First is { } head && earlyEchoes.Remove(head.Value.Key))
                    {
                        pendingKeys.Remove(head.Value.Key);
                        pending.RemoveFirst();
                        completed++;
                        acked++;

                        var percent = (int)(completed * 100L / totalChunks);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                        var decile = percent / 10;
                        if (decile != lastLoggedDecile)
                        {
                            lastLoggedDecile = decile;
                            trace?.Invoke($"[Node {nodeId}] 写入进度 {percent}%（{completed}/{totalChunks} 帧，窗口={window}，" +
                                          $"耗时 {Stopwatch.GetElapsedTime(writeStart).TotalSeconds:F1}s）");
                        }
                    }
                }

                // 清空与已处理应答对应的信号量计数，避免忙等
                while (gate.Wait(0)) { }

                // 清空信号量瞬间可能又有应答进入队列，优先处理
                if (!inbound.IsEmpty) continue;

                if (deviceError && acked == 0)
                {
                    // 高速（如 1000K）下设备收到未就绪的写入帧可能返回 abort，
                    // 少量错误时降窗并整体重发，超过阈值才判定失败。
                    writeErrors++;
                    if (writeErrors > F503MaxWriteErrors)
                    {
                        trace?.Invoke($"[Node {nodeId}] 写入阶段错误应答超过 {F503MaxWriteErrors} 次，升级失败");
                        return false;
                    }

                    window = 1;
                    successStreak = 0;
                    var retryNow = Stopwatch.GetTimestamp();
                    foreach (var block in pending)
                    {
                        block.Attempts++;
                        block.LastSentTimestamp = retryNow;
                        _canBus.Send(block.Frame);
                    }
                    trace?.Invoke($"[Node {nodeId}] 写入错误重试（第 {writeErrors} 次），窗口调整为 {window}");
                    continue;
                }

                if (acked > 0)
                {
                    // 有进展：重置所有在途帧的超时基准，并在稳定后逐步增大窗口
                    successStreak += acked;
                    if (successStreak >= Math.Max(8, window) && window < F503WriteWindowMax)
                    {
                        var oldWindow = window;
                        window = Math.Min(window * 2, F503WriteWindowMax);
                        successStreak = 0;
                        trace?.Invoke($"[Node {nodeId}] 写入窗口扩大 {oldWindow}->{window}");
                    }

                    var now = Stopwatch.GetTimestamp();
                    foreach (var block in pending)
                        block.LastSentTimestamp = now;
                    continue;
                }

                if (pending.Count == 0) continue;

                var headBlock = pending.First!.Value;
                var elapsedMs = (int)Stopwatch.GetElapsedTime(headBlock.LastSentTimestamp).TotalMilliseconds;
                var remainingMs = F503BlockTimeoutMs - elapsedMs;
                if (remainingMs > 0)
                {
                    await gate.WaitAsync(remainingMs, ct);
                    continue;
                }

                if (headBlock.Attempts >= F503BlockMaxAttempts)
                {
                    trace?.Invoke($"[Node {nodeId}] 写入超时（偏移 0x{headBlock.Index * 4:X6}），升级失败");
                    return false;
                }

                // 超时：批量重发全部在途帧（写同一偏移数据是幂等的），
                // 避免逐个等待超时导致长时间卡顿；同时缩小窗口。
                window = Math.Max(1, window / 2);
                successStreak = 0;
                var resendNow = Stopwatch.GetTimestamp();
                foreach (var block in pending)
                {
                    block.Attempts++;
                    block.LastSentTimestamp = resendNow;
                    _canBus.Send(block.Frame);
                }
                trace?.Invoke($"[Node {nodeId}] 写入超时，批量重发 {pending.Count} 帧，窗口调整为 {window}");
            }

            var writeSeconds = Math.Max(0.001, Stopwatch.GetElapsedTime(writeStart).TotalSeconds);
            trace?.Invoke($"[Node {nodeId}] 写入完成：{totalChunks} 帧，耗时 {writeSeconds:F1}s，" +
                          $"平均 {totalChunks / writeSeconds:F0} 帧/s");
            return true;
        }
        finally
        {
            _nodeHandlers.TryRemove(nodeId, out _);
        }
    }

    /// <summary>
    /// 发送一帧并等待该节点的回显或错误应答。非回显、非错误的报文会被忽略。
    /// </summary>
    private async Task<F503FrameResult> SendF503FrameAsync(
        byte nodeId, byte[] request, int timeoutMs, CancellationToken ct, Action<string>? trace,
        bool acceptAnyResponse = false)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _nodeHandlers[nodeId] = frame =>
        {
            var data = frame.ToArray();
            if (acceptAnyResponse || IsF503Error(data) || IsEcho(data, request))
            {
                trace?.Invoke($"[Node {nodeId}] RX 0x{frame.Id:X3}: {FormatHex(data)}");
                tcs.TrySetResult(data);
            }
            else
            {
                // 非回显/错误帧也打印出来，便于排查设备实际返回内容
                trace?.Invoke($"[Node {nodeId}] RX 0x{frame.Id:X3}: {FormatHex(data)}（非预期应答，继续等待）");
            }
        };

        try
        {
            trace?.Invoke($"[Node {nodeId}] TX 0x{0x600u + nodeId:X3}: {FormatHex(request)}");
            _canBus.Send(new CanFrame(0x600u + nodeId, request));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            byte[] response;
            try
            {
                response = await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return F503FrameResult.Timeout;
            }

            return IsF503Error(response) ? F503FrameResult.Error : F503FrameResult.Echo;
        }
        finally
        {
            _nodeHandlers.TryRemove(nodeId, out _);
        }
    }

    private async Task<bool> SendF503AndWaitEchoAsync(
        byte nodeId, byte[] request, int timeoutMs, int retries, CancellationToken ct,
        Action<string>? trace = null, bool acceptAnyResponse = false, bool noResponseIsSuccess = false)
    {
        for (var attempt = 0; attempt <= retries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var result = await SendF503FrameAsync(nodeId, request, timeoutMs, ct, trace, acceptAnyResponse);
            if (result == F503FrameResult.Echo)
                return true; // 回显（或任意非错误应答）即成功

            if (result == F503FrameResult.Error)
            {
                trace?.Invoke($"[Node {nodeId}] 设备返回错误应答");
                return false;
            }

            trace?.Invoke($"[Node {nodeId}] RX 超时({timeoutMs}ms)，重试 {attempt + 1}/{retries + 1}");
        }

        return noResponseIsSuccess;
    }

    private static bool IsEcho(byte[] response, byte[] request) =>
        response.Length >= request.Length && response.AsSpan(0, request.Length).SequenceEqual(request);

    // 错误应答：(0x600+站地址) + 80 00 00 00 + 错误码(4字节)
    private static bool IsF503Error(byte[] response) => response.Length >= 1 && response[0] == 0x80;

    private static string FormatHex(byte[] data) => string.Join(" ", data.Select(b => b.ToString("X2")));

    private async Task<byte[]?> SendStandardAndWaitAsync(byte nodeId, byte subIndex, byte[] data, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _nodeHandlers[nodeId] = frame => tcs.TrySetResult(frame.ToArray());
        try
        {
            var frame = new CanFrame(nodeId, [0x23, 0x00, 0x23, subIndex, data[0], data[1], data[2], data[3]]);
            _canBus.Send(frame);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1000);
            try
            {
                return await tcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
        finally
        {
            _nodeHandlers.TryRemove(nodeId, out _);
        }
    }

    private static bool VerifyResponse(byte[] data, byte subIndex) =>
        data.Length >= 4 && data[0] == 0x60 && data[1] == 0x00 && data[2] == 0x23 && data[3] == subIndex;

    private static ushort CalculateCrc16(byte[] data)
    {
        byte hi = 0xFF, lo = 0xFF;
        foreach (var b in data)
        {
            var idx = lo ^ b;
            lo = (byte)(hi ^ CrcHi[idx]);
            hi = CrcLo[idx];
        }
        return (ushort)((hi << 8) | lo);
    }

    private static readonly byte[] CrcHi = {
        0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81,
        0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0,
        0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01,
        0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41,
        0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81,
        0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0,
        0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01,
        0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40,
        0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81,
        0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0,
        0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01,
        0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41,
        0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81,
        0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0,
        0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01,
        0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81, 0x40, 0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41,
        0x00, 0xC1, 0x81, 0x40, 0x01, 0xC0, 0x80, 0x41, 0x01, 0xC0, 0x80, 0x41, 0x00, 0xC1, 0x81,
        0x40
    };

    private static readonly byte[] CrcLo = {
        0x00, 0xC0, 0xC1, 0x01, 0xC3, 0x03, 0x02, 0xC2, 0xC6, 0x06, 0x07, 0xC7, 0x05, 0xC5, 0xC4,
        0x04, 0xCC, 0x0C, 0x0D, 0xCD, 0x0F, 0xCF, 0xCE, 0x0E, 0x0A, 0xCA, 0xCB, 0x0B, 0xC9, 0x09,
        0x08, 0xC8, 0xD8, 0x18, 0x19, 0xD9, 0x1B, 0xDB, 0xDA, 0x1A, 0x1E, 0xDE, 0xDF, 0x1F, 0xDD,
        0x1D, 0x1C, 0xDC, 0x14, 0xD4, 0xD5, 0x15, 0xD7, 0x17, 0x16, 0xD6, 0xD2, 0x12, 0x13, 0xD3,
        0x11, 0xD1, 0xD0, 0x10, 0xF0, 0x30, 0x31, 0xF1, 0x33, 0xF3, 0xF2, 0x32, 0x36, 0xF6, 0xF7,
        0x37, 0xF5, 0x35, 0x34, 0xF4, 0x3C, 0xFC, 0xFD, 0x3D, 0xFF, 0x3F, 0x3E, 0xFE, 0xFA, 0x3A,
        0x3B, 0xFB, 0x39, 0xF9, 0xF8, 0x38, 0x28, 0xE8, 0xE9, 0x29, 0xEB, 0x2B, 0x2A, 0xEA, 0xEE,
        0x2E, 0x2F, 0xEF, 0x2D, 0xED, 0xEC, 0x2C, 0xE4, 0x24, 0x25, 0xE5, 0x27, 0xE7, 0xE6, 0x26,
        0x22, 0xE2, 0xE3, 0x23, 0xE1, 0x21, 0x20, 0xE0, 0xA0, 0x60, 0x61, 0xA1, 0x63, 0xA3, 0xA2,
        0x62, 0x66, 0xA6, 0xA7, 0x67, 0xA5, 0x65, 0x64, 0xA4, 0x6C, 0xAC, 0xAD, 0x6D, 0xAF, 0x6F,
        0x6E, 0xAE, 0xAA, 0x6A, 0x6B, 0xAB, 0x69, 0xA9, 0xA8, 0x68, 0x78, 0xB8, 0xB9, 0x79, 0xBB,
        0x7B, 0x7A, 0xBA, 0xBE, 0x7E, 0x7F, 0xBF, 0x7D, 0xBD, 0xBC, 0x7C, 0xB4, 0x74, 0x75, 0xB5,
        0x77, 0xB7, 0xB6, 0x76, 0x72, 0xB2, 0xB3, 0x73, 0xB1, 0x71, 0x70, 0xB0, 0x50, 0x90, 0x91,
        0x51, 0x93, 0x53, 0x52, 0x92, 0x96, 0x56, 0x57, 0x97, 0x55, 0x95, 0x94, 0x54, 0x9C, 0x5C,
        0x5D, 0x9D, 0x5F, 0x9F, 0x9E, 0x5E, 0x5A, 0x9A, 0x9B, 0x5B, 0x99, 0x59, 0x58, 0x98, 0x88,
        0x48, 0x49, 0x89, 0x4B, 0x8B, 0x8A, 0x4A, 0x4E, 0x8E, 0x8F, 0x4F, 0x8D, 0x4D, 0x4C, 0x8C,
        0x44, 0x84, 0x85, 0x45, 0x87, 0x47, 0x46, 0x86, 0x82, 0x42, 0x43, 0x83, 0x41, 0x81, 0x80,
        0x40
    };
}
