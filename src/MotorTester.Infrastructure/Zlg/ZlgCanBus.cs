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
    private const int RxChannelCapacity = 8000;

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

    public ZlgCanBus(ILogger<ZlgCanBus> logger)
    {
        _logger = logger;
    }

    public event Action<CanFrame>? FrameReceived;
    public event Action<CanFrame>? FrameSent;
    public event Action<CanBusStatus>? StatusChanged;

    public async Task OpenAsync(CanBusConfig config)
    {
        _devIndex = config.DeviceIndex;
        _channel  = config.Channel;

        Close();

        _logger.LogInformation("正在打开CAN设备 DevIndex={DevIndex} Channel={Channel} BaudRate={BaudRate}",
            _devIndex, _channel, config.BaudRate);

        if (ZlgNative.VCI_OpenDevice(DeviceType, _devIndex, 0) != 1)
        {
            _logger.LogError("VCI_OpenDevice 失败 DevIndex={DevIndex}", _devIndex);
            throw new InvalidOperationException("VCI_OpenDevice 失败，请检查设备连接。若多次失败，请重启应用后重试。");
        }

        if (!BaudTimings.TryGetValue(config.BaudRate, out var timing))
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("不支持的波特率 BaudRate={BaudRate}", config.BaudRate);
            throw new ArgumentOutOfRangeException(nameof(config.BaudRate));
        }

        var initCfg = new VCI_INIT_CONFIG
        {
            AccCode  = 0x00000000,
            AccMask  = 0xFFFFFFFF,
            Filter   = 1,
            Timing0  = timing.T0,
            Timing1  = timing.T1,
            Mode     = 0
        };

        if (ZlgNative.VCI_InitCAN(DeviceType, _devIndex, _channel, ref initCfg) != 1)
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("VCI_InitCAN 失败 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
            throw new InvalidOperationException("VCI_InitCAN 失败。");
        }

        ZlgNative.VCI_ClearBuffer(DeviceType, _devIndex, _channel);

        if (ZlgNative.VCI_StartCAN(DeviceType, _devIndex, _channel) != 1)
        {
            ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
            _logger.LogError("VCI_StartCAN 失败 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
            throw new InvalidOperationException("VCI_StartCAN 失败。");
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _ = Task.Factory.StartNew(() => ReceiveLoop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = Task.Factory.StartNew(() => DispatchLoop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = Task.Factory.StartNew(() => SendLoop(token), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

        _logger.LogInformation("CAN设备已成功打开 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
        _isConnected = true;
        StatusChanged?.Invoke(CanBusStatus.Connected);
        await Task.CompletedTask;
    }

    public void Close()
    {
        if (!_isConnected)
            return;

        _logger.LogInformation("正在关闭CAN设备 DevIndex={DevIndex} Channel={Channel}", _devIndex, _channel);
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        ZlgNative.VCI_CloseDevice(DeviceType, _devIndex);
        _isConnected = false;
        StatusChanged?.Invoke(CanBusStatus.Disconnected);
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

    // ── 接收线程（AboveNormal）──────────────────────────────────────────
    private unsafe void ReceiveLoop(CancellationToken ct)
    {
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        var buf = stackalloc VCI_CAN_OBJ[RxBatchSize];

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
                var data = new byte[len];
                for (int j = 0; j < len; j++)
                    data[j] = obj.Data[j];

                var frame = new CanFrame(obj.ID, data, obj.ExternFlag != 0, obj.RemoteFlag != 0);

                if (!_rxChannel.Writer.TryWrite(frame))
                    Interlocked.Increment(ref _rxDropCount);
                else
                    Interlocked.Increment(ref _rxCount);
            }
        }
    }

    // ── 分发线程（Normal）──────────────────────────────────────────────
    private async Task DispatchLoop(CancellationToken ct)
    {
        await foreach (var frame in _rxChannel.Reader.ReadAllAsync(ct))
        {
            try { FrameReceived?.Invoke(frame); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "分发CAN帧异常 FrameId=0x{FrameId:X}", frame.Id);
            }
        }
    }

    // ── 发送线程（Normal）──────────────────────────────────────────────
    private unsafe void SendLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!_txChannel.Reader.TryRead(out var frame))
            {
                Thread.Sleep(1);
                continue;
            }

            var obj = new VCI_CAN_OBJ
            {
                ID          = frame.Id,
                DataLen     = (byte)Math.Min(frame.Data?.Length ?? 0, 8),
                ExternFlag  = (byte)(frame.IsExtended ? 1 : 0),
                RemoteFlag  = (byte)(frame.IsRemote   ? 1 : 0),
                SendType    = 0,
                TimeFlag    = 0
            };

            if (frame.Data != null)
                for (int i = 0; i < obj.DataLen; i++)
                    obj.Data[i] = frame.Data[i];

            uint result = ZlgNative.VCI_Transmit(DeviceType, _devIndex, _channel, &obj, 1);
            if (result == 1)
            {
                Interlocked.Increment(ref _txCount);
                try { FrameSent?.Invoke(frame); }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "发送CAN帧回调异常 FrameId=0x{FrameId:X}", frame.Id);
                }
            }
            else
            {
                Interlocked.Increment(ref _txErrorCount);
                _logger.LogError("发送CAN帧失败 FrameId=0x{FrameId:X} Data={Data}",
                    frame.Id, BitConverter.ToString(frame.Data ?? []));
                StatusChanged?.Invoke(CanBusStatus.Error);
            }
        }
    }

    public void Dispose()
    {
        Close();
        _cts?.Dispose();
    }
}
