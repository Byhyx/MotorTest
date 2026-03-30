using System.IO.Ports;
using MotorTester.Core.Abstractions;

namespace MotorTester.Infrastructure.Modbus;

/// <summary>
/// Modbus RTU 客户端实现（手写帧，无第三方依赖）
/// 支持 FC03 / FC04 / FC06 / FC10，支持优先级队列
/// </summary>
public sealed class ModbusRtuClient : IModbusClient, IDisposable
{
    private SerialPort? _port;
    private readonly ModbusRequestQueue _queue = new();
    private ModbusConnectionStatus _status = ModbusConnectionStatus.Disconnected;

    public ModbusConnectionStatus Status => _status;
    public ModbusConfig? CurrentConfig { get; private set; }
    public event Action<ModbusConnectionStatus>? StatusChanged;

    // ── 连接管理 ─────────────────────────────────────────────────────────────

    public void Connect(ModbusConfig config)
    {
        Disconnect();

        var parity = config.Parity switch
        {
            "Odd"  => Parity.Odd,
            "Even" => Parity.Even,
            _      => Parity.None
        };
        var stopBits = config.StopBits switch
        {
            2f   => StopBits.Two,
            1.5f => StopBits.OnePointFive,
            _    => StopBits.One
        };

        _port = new SerialPort(config.PortName, config.BaudRate, parity, config.DataBits, stopBits)
        {
            ReadTimeout  = config.TimeoutMs,
            WriteTimeout = config.TimeoutMs
        };
        _port.Open();
        CurrentConfig = config;
        SetStatus(ModbusConnectionStatus.Connected);
    }

    public void Disconnect()
    {
        if (_port is { IsOpen: true })
            _port.Close();
        _port?.Dispose();
        _port = null;
        CurrentConfig = null;
        SetStatus(ModbusConnectionStatus.Disconnected);
    }

    // ── 公共读写 API ─────────────────────────────────────────────────────────

    public Task<ushort[]> ReadHoldingRegistersAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct)
        => ReadRegistersAsync(0x03, slaveId, startAddress, count, priority, ct);

    public Task<ushort[]> ReadInputRegistersAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct)
        => ReadRegistersAsync(0x04, slaveId, startAddress, count, priority, ct);

    public async Task WriteRegisterAsync(byte slaveId, ushort address, ushort value, ModbusPriority priority, CancellationToken ct)
    {
        // FC06: 写单个寄存器
        var req = new byte[8];
        req[0] = slaveId;
        req[1] = 0x06;
        req[2] = (byte)(address >> 8);
        req[3] = (byte)(address & 0xFF);
        req[4] = (byte)(value >> 8);
        req[5] = (byte)(value & 0xFF);
        AppendCrc(req, 6);

        using (await _queue.EnqueueAsync(priority, ct))
        {
            var resp = await SendReceiveAsync(req, 8, ct);
            ValidateEcho(req, resp, 8);
        }
    }

    public async Task WriteRegistersAsync(byte slaveId, ushort startAddress, ushort[] values, ModbusPriority priority, CancellationToken ct)
    {
        // FC16: 写多个寄存器
        int byteCount = values.Length * 2;
        var req = new byte[9 + byteCount];
        req[0] = slaveId;
        req[1] = 0x10;
        req[2] = (byte)(startAddress >> 8);
        req[3] = (byte)(startAddress & 0xFF);
        req[4] = (byte)(values.Length >> 8);
        req[5] = (byte)(values.Length & 0xFF);
        req[6] = (byte)byteCount;
        for (int i = 0; i < values.Length; i++)
        {
            req[7 + i * 2] = (byte)(values[i] >> 8);
            req[8 + i * 2] = (byte)(values[i] & 0xFF);
        }
        AppendCrc(req, req.Length - 2);

        using (await _queue.EnqueueAsync(priority, ct))
        {
            await SendReceiveAsync(req, 8, ct);
        }
    }

    public async Task SendRawAsync(byte[] data, CancellationToken ct = default)
    {
        EnsureConnected();
        using (await _queue.EnqueueAsync(ModbusPriority.Normal, ct))
        {
            _port!.DiscardInBuffer();
            _port.Write(data, 0, data.Length);
        }
    }

    // ── 内部实现 ─────────────────────────────────────────────────────────────

    private async Task<ushort[]> ReadRegistersAsync(byte fc, byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct)
    {
        var req = new byte[8];
        req[0] = slaveId;
        req[1] = fc;
        req[2] = (byte)(startAddress >> 8);
        req[3] = (byte)(startAddress & 0xFF);
        req[4] = (byte)(count >> 8);
        req[5] = (byte)(count & 0xFF);
        AppendCrc(req, 6);

        int expectedLen = 5 + count * 2;

        using (await _queue.EnqueueAsync(priority, ct))
        {
            var resp = await SendReceiveAsync(req, expectedLen, ct);
            ValidateResponse(resp, slaveId, fc, expectedLen);

            var result = new ushort[count];
            for (int i = 0; i < count; i++)
                result[i] = (ushort)((resp[3 + i * 2] << 8) | resp[4 + i * 2]);
            return result;
        }
    }

    private async Task<byte[]> SendReceiveAsync(byte[] request, int expectedLen, CancellationToken ct)
    {
        EnsureConnected();
        _port!.DiscardInBuffer();
        _port.Write(request, 0, request.Length);

        var buffer = new byte[expectedLen];
        int received = 0;
        var deadline = DateTime.UtcNow.AddMilliseconds(_port.ReadTimeout);

        while (received < expectedLen)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Modbus 响应超时（已收 {received}/{expectedLen} 字节）");

            int n = _port.Read(buffer, received, expectedLen - received);
            received += n;
            if (n == 0) await Task.Delay(5, ct);
        }

        ValidateCrc(buffer, expectedLen);
        return buffer;
    }

    private void EnsureConnected()
    {
        if (_port is not { IsOpen: true })
            throw new InvalidOperationException("Modbus 未连接");
    }

    private static void ValidateResponse(byte[] resp, byte slaveId, byte fc, int expectedLen)
    {
        if (resp[0] != slaveId)
            throw new InvalidDataException($"从站 ID 不匹配：期望 {slaveId}，收到 {resp[0]}");
        if (resp[1] == (fc | 0x80))
            throw new InvalidDataException($"Modbus 异常响应，错误码 0x{resp[2]:X2}");
        if (resp[1] != fc)
            throw new InvalidDataException($"功能码不匹配：期望 0x{fc:X2}，收到 0x{resp[1]:X2}");
    }

    private static void ValidateEcho(byte[] req, byte[] resp, int len)
    {
        for (int i = 0; i < len; i++)
            if (req[i] != resp[i])
                throw new InvalidDataException("FC06 响应与请求不一致");
    }

    // ── CRC16 ────────────────────────────────────────────────────────────────

    private static void AppendCrc(byte[] buf, int dataLen)
    {
        ushort crc = CalcCrc(buf, dataLen);
        buf[dataLen]     = (byte)(crc & 0xFF);
        buf[dataLen + 1] = (byte)(crc >> 8);
    }

    private static void ValidateCrc(byte[] buf, int len)
    {
        ushort expected = CalcCrc(buf, len - 2);
        ushort actual   = (ushort)((buf[len - 1] << 8) | buf[len - 2]);
        if (expected != actual)
            throw new InvalidDataException($"CRC 校验失败：期望 0x{expected:X4}，收到 0x{actual:X4}");
    }

    private static ushort CalcCrc(byte[] buf, int len)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < len; i++)
        {
            crc ^= buf[i];
            for (int j = 0; j < 8; j++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    private void SetStatus(ModbusConnectionStatus s)
    {
        _status = s;
        StatusChanged?.Invoke(s);
    }

    public void Dispose() => Disconnect();
}
