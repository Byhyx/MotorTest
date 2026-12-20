using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Protocols;

namespace MotorTester.Infrastructure.Zlg;

public sealed class ZlgCanBus : ICanBus, IDisposable
{
    private readonly ILogger<ZlgCanBus> _logger;
    private const uint DeviceType = 4; // USBCAN2
    private const int RxBatchSize = 2000;
    private const int TxBatchSize = 48;
    private const int RxChannelCapacity = 8000;
    // 发送线程等待短暂时间以合并同一批连续入队的帧，降低 USB 发送事务次数
    private static readonly long TxCoalesceTicks = (long)(Stopwatch.Frequency * 0.0002);

    // Timing0/Timing1 per baud rate (ZLG standard values)
    private static readonly Dictionary<BaudRate, (byte T0, byte T1)> BaudTimings = new()
    {
        { BaudRate.Baud125K,  (0x03, 0x1C) },
        { BaudRate.Baud250K,  (0x01, 0x1C) },
        { BaudRate.Baud500K,  (0x00, 0x1C) },
        { BaudRate.Baud1000K, (0x00, 0x14) },
    };

    private uint _devIndex;
    private uint _channel;

    private readonly Channel<CanFrame> _rxChannel = Channel.CreateBounded<CanFrame>(
        new BoundedChannelOptions(RxChannelCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });

    private readonly Channel<CanFrame> _txChannel = Channel.CreateUnbounded<CanFrame>(
        new UnboundedChannelOptions { SingleReader = true });

    private long _rxCount;
    private long _txCount;
    private long _rxDropCount;
    private long _txErrorCount;

    private CancellationTokenSource? _cts;
    private bool _isConnected;
    private CanBusStatus _lastStatus = CanBusStatus.Disconnected;
    private Task? _receiveTask;
    private Task? _dispatchTask;
    private Task? _sendTask;
    private readonly object _lifecycleLock = new();

    public ZlgCanBus(ILogger<ZlgCanBus> logger)
    {
        _logger = logger;
    }

    public event Action<CanFrame>? FrameReceived;
    public event Action<CanFrame>? FrameSent;
    public event Action<CanBusStatus>? StatusChanged;

    private void FireStatusChanged(CanBusStatus newStatus)
    {
        if (_lastStatus == newStatus) return;
        _lastStatus = newStatus;
        StatusChanged?.Invoke(newStatus);
    }

    public async Task OpenAsync(CanBusConfig config)
    {
        _devIndex = config.DeviceIndex;
        _channel  = config.Channel;

        Close();

        _logger.LogInformation("姝ｅ湪鎵撳紑CAN璁惧 DevIndex={DevIndex} Channel={Channel} BaudRate={BaudRate}",
            _devIndex, _channel, config.BaudRate);

        var deviceOpened = false;
        for (int retry = 0; retry < 3; retry++)
        {
            if (ZlgNative.VCI_OpenDevice(DeviceType, _devIndex, 0) == 1)
            {
                deviceOpened = true;
                break;
            }
            if (retry < 2)
            {
                _logger.LogWarning("VCI_OpenDevice 失败，200ms后重试 ({Retry}/3)", retry + 1);
                Thread.Sleep(200);
            }
        }

        if (!deviceOpened)
        {
            _logger.LogError("VCI_OpenDevice 失败（重试3次） DevIndex={DevIndex}", _devIndex);
            throw new InvalidOperationException("VCI_OpenDevice failed.");
        }

        if (!BaudTimings.TryGetValue(config.BaudRate, out var timing))
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("涓嶆敮鎸佺殑娉㈢壒鐜?BaudRate={BaudRate}", config.BaudRate);
            throw new ArgumentOutOfRangeException(nameof(config.BaudRate));
        }

        var initCfg = new VCI_INIT_CONFIG
        {
            AccCode  = 0x00000000,
            AccMask  = 0xFFFFFFFF,
            Filter   = 1,
            Timing0  = timing.T0,
            Timing1  = timing.T1,
            Mode     = (byte)(config.ListenOnly ? 1 : 0)
        };

        _logger.LogInformation("CAN初始化 Mode={Mode} (0=正常, 1=只听)", initCfg.Mode);

        if (ZlgNative.VCI_InitCAN(DeviceType, _devIndex, _channel, ref initCfg) != 1)
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("VCI_InitCAN 澶辫触 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
            throw new InvalidOperationException("VCI_InitCAN failed.");
        }

        ZlgNative.VCI_ClearBuffer(DeviceType, _devIndex, _channel);

        Thread.Sleep(50); // 等待 InitCAN 生效，避免 StartCAN 立即失败

        var canStarted = false;
        for (int retry = 0; retry < 3; retry++)
        {
            if (ZlgNative.VCI_StartCAN(DeviceType, _devIndex, _channel) == 1)
            {
                canStarted = true;
                break;
            }
            if (retry < 2)
            {
                _logger.LogWarning("VCI_StartCAN 失败，200ms后重试 ({Retry}/3)", retry + 1);
                Thread.Sleep(200);
            }
        }

        if (!canStarted)
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("VCI_StartCAN 失败（重试3次） DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
            throw new InvalidOperationException("VCI_StartCAN failed.");
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _receiveTask = Task.Factory.StartNew(() => ReceiveLoop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _dispatchTask = Task.Run(() => DispatchLoop(token), token);
        _sendTask = Task.Factory.StartNew(() => SendLoopAsync(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

        _logger.LogInformation("CAN璁惧宸叉垚鍔熸墦寮€ DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
        _isConnected = true;
        FireStatusChanged(CanBusStatus.Connected);
        await Task.CompletedTask;
    }

    public void Close()
    {
        CancellationTokenSource? cts;
        Task? receiveTask;
        Task? dispatchTask;
        Task? sendTask;
        bool wasConnected;

        lock (_lifecycleLock)
        {
            wasConnected = _isConnected;
            cts = _cts;
            receiveTask = _receiveTask;
            dispatchTask = _dispatchTask;
            sendTask = _sendTask;

            _isConnected = false;
            _cts = null;
            _receiveTask = null;
            _dispatchTask = null;
            _sendTask = null;
        }

        if (!wasConnected && cts is null)
            return;

        _logger.LogInformation("正在关闭CAN设备 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
        cts?.Cancel();
        WaitLoopStop(receiveTask, nameof(ReceiveLoop));
        WaitLoopStop(dispatchTask, nameof(DispatchLoop));
        WaitLoopStop(sendTask, nameof(SendLoopAsync));
        cts?.Dispose();
        ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
        Thread.Sleep(100); // 等待驱动完全释放设备，否则立即 OpenDevice 可能失败
        FireStatusChanged(CanBusStatus.Disconnected);
    }

    public void Send(CanFrame frame)
    {
        _txChannel.Writer.TryWrite(frame);
    }

    public CanBusStats GetStats() =>
        new(Interlocked.Read(ref _rxCount),
            Interlocked.Read(ref _txCount),
            Interlocked.Read(ref _rxDropCount),
            Interlocked.Read(ref _txErrorCount));

    // 鈹€鈹€ 鎺ユ敹绾跨▼锛圓boveNormal锛夆攢鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
    private unsafe void ReceiveLoop(CancellationToken ct)
    {
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        var buf = stackalloc VCI_CAN_OBJ[RxBatchSize];
        Span<byte> dataBuffer = stackalloc byte[8];

        while (!ct.IsCancellationRequested)
        {
            uint count = ZlgNative.VCI_Receive(DeviceType, _devIndex, _channel, buf, RxBatchSize, 5);
            if (count == 0 || count > (uint)RxBatchSize)
            {
                Thread.Sleep(1);
                continue;
            }

            for (uint i = 0; i < count; i++)
            {
                var obj = buf[i];
                int len = Math.Min(obj.DataLen, (byte)8);
                for (int j = 0; j < len; j++)
                    dataBuffer[j] = obj.Data[j];

                var frame = new CanFrame(obj.ID, dataBuffer[..len], obj.ExternFlag != 0, obj.RemoteFlag != 0);

                if (!_rxChannel.Writer.TryWrite(frame))
                    Interlocked.Increment(ref _rxDropCount);
                else
                    Interlocked.Increment(ref _rxCount);
            }
        }
    }

    // 鈹€鈹€ 鍒嗗彂绾跨▼锛圢ormal锛夆攢鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
    private async Task DispatchLoop(CancellationToken ct)
    {
        try
        {
            await foreach (var frame in _rxChannel.Reader.ReadAllAsync(ct))
            {
                try { FrameReceived?.Invoke(frame); }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "鍒嗗彂CAN甯у紓甯?FrameId=0x{FrameId:X}", frame.Id);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    // ── 发送线程（Normal，批量合并发送以降低 USB 事务开销）────────────────────────
    private async Task SendLoopAsync(CancellationToken ct)
    {
        var batch = new CanFrame[TxBatchSize];
        try
        {
            while (await _txChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                int count = 0;
                while (count < TxBatchSize && _txChannel.Reader.TryRead(out var frame))
                    batch[count++] = frame;

                if (count > 0 && count < TxBatchSize)
                {
                    var deadline = Stopwatch.GetTimestamp() + TxCoalesceTicks;
                    while (count < TxBatchSize)
                    {
                        if (_txChannel.Reader.TryRead(out var extra))
                        {
                            batch[count++] = extra;
                            continue;
                        }
                        if (Stopwatch.GetTimestamp() >= deadline)
                            break;
                        Thread.SpinWait(20);
                    }
                }

                if (count > 0)
                    SendFramesBatch(batch, count, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private unsafe void SendFramesBatch(CanFrame[] frames, int count, CancellationToken ct)
    {
        var objs = stackalloc VCI_CAN_OBJ[count];
        for (int idx = 0; idx < count; idx++)
        {
            var frame = frames[idx];
            var obj = new VCI_CAN_OBJ
            {
                ID          = frame.Id,
                DataLen     = (byte)Math.Min(frame.DataLength, 8),
                ExternFlag  = (byte)(frame.IsExtended ? 1 : 0),
                RemoteFlag  = (byte)(frame.IsRemote   ? 1 : 0),
                SendType    = 0,
                TimeFlag    = 0
            };
            for (int i = 0; i < obj.DataLen; i++)
                obj.Data[i] = frame.GetByte(i);
            objs[idx] = obj;
        }

        int offset = 0;
        int zeroRetries = 0;
        while (offset < count && !ct.IsCancellationRequested)
        {
            uint remaining = (uint)(count - offset);
            uint sent = ZlgNative.VCI_Transmit(DeviceType, _devIndex, _channel, objs + offset, remaining);
            if (sent > remaining)
                sent = remaining;

            if (sent > 0)
            {
                zeroRetries = 0;
                Interlocked.Add(ref _txCount, sent);
                FireStatusChanged(CanBusStatus.Connected);
                var frameSent = FrameSent;
                if (frameSent != null)
                {
                    for (int i = 0; i < (int)sent; i++)
                    {
                        var f = frames[offset + i];
                        try { frameSent.Invoke(f); }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "发送CAN帧回调异常 FrameId=0x{FrameId:X}", f.Id);
                        }
                    }
                }
                offset += (int)sent;
                continue;
            }

            // 发送缓冲满时短暂等待重试，避免整批丢帧
            if (++zeroRetries <= 3)
            {
                Thread.Sleep(1);
                continue;
            }

            // 连续失败：记录当前帧错误并跳过，继续尝试剩余帧
            var failedFrame = frames[offset];
            Interlocked.Increment(ref _txErrorCount);
            _logger.LogError("发送CAN帧失败 FrameId=0x{FrameId:X} Data={Data}",
                failedFrame.Id, BitConverter.ToString(failedFrame.ToArray()));
            FireStatusChanged(CanBusStatus.Error);
            offset++;
            zeroRetries = 0;
        }
    }

    public void Dispose()
    {
        Close();
    }

    private void WaitLoopStop(Task? task, string loopName)
    {
        if (task is null) return;

        try
        {
            if (!task.Wait(TimeSpan.FromSeconds(2)))
                _logger.LogWarning("{LoopName}未在超时时间内退出", loopName);
        }
        catch (AggregateException ex)
        {
            _logger.LogWarning(ex.Flatten(), "{LoopName}退出时发生异常", loopName);
        }
    }
}

