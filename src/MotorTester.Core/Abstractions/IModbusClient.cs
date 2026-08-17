namespace MotorTester.Core.Abstractions;

public enum ModbusConnectionStatus { Disconnected, Connected, Error }

public enum ModbusPriority { Normal = 0, High = 1 }

public readonly record struct ModbusTrafficStats(long RxCount, long TxCount);

public readonly record struct ModbusRawFrame(byte SlaveId, byte[] Data);

public interface IModbusClient
{
    ModbusConnectionStatus Status { get; }
    ModbusConfig? CurrentConfig { get; }
    ModbusTrafficStats TrafficStats { get; }
    event Action<ModbusConnectionStatus>? StatusChanged;
    event Action<ModbusTrafficStats>? TrafficStatsChanged;
    event Action<ModbusRawFrame>? FrameSent;
    event Action<ModbusRawFrame>? FrameReceived;

    void Connect(ModbusConfig config);
    void Disconnect();

    /// <summary>读保持寄存器 FC03，返回 registers 数组</summary>
    Task<ushort[]> ReadHoldingRegistersAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct);

    /// <summary>读输入寄存器 FC04</summary>
    Task<ushort[]> ReadInputRegistersAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct);

    /// <summary>读线圈 FC01，返回 bit 数组</summary>
    Task<bool[]> ReadCoilsAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct);

    /// <summary>读离散输入 FC02，返回 bit 数组</summary>
    Task<bool[]> ReadDiscreteInputsAsync(byte slaveId, ushort startAddress, ushort count, ModbusPriority priority, CancellationToken ct);

    /// <summary>写单个寄存器 FC06</summary>
    Task WriteRegisterAsync(byte slaveId, ushort address, ushort value, ModbusPriority priority, CancellationToken ct);

    /// <summary>写多个寄存器 FC16</summary>
    Task WriteRegistersAsync(byte slaveId, ushort startAddress, ushort[] values, ModbusPriority priority, CancellationToken ct);

    /// <summary>写单个线圈 FC05</summary>
    Task WriteCoilAsync(byte slaveId, ushort address, bool value, ModbusPriority priority, CancellationToken ct);

    /// <summary>写多个线圈 FC15</summary>
    Task WriteCoilsAsync(byte slaveId, ushort startAddress, bool[] values, ModbusPriority priority, CancellationToken ct);

    /// <summary>发送原始字节串（不封装协议，不等待响应）</summary>
    Task SendRawAsync(byte[] data, CancellationToken ct = default);
}

public class ModbusConfig
{
    public string PortName    { get; set; } = "COM1";
    public int    BaudRate    { get; set; } = 9600;
    public int    DataBits    { get; set; } = 8;
    public string Parity      { get; set; } = "None";   // None/Odd/Even
    public float  StopBits    { get; set; } = 1;
    public int    TimeoutMs   { get; set; } = 1000;
    public byte   DefaultSlaveId { get; set; } = 1;
}
