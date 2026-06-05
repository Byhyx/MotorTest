using MotorTester.Core.Protocols;

namespace MotorTester.Core.Abstractions;

/// <summary>CIA402 电机控制器接口</summary>
public interface IMotorController
{
    /// <summary>当前 CIA402 状态</summary>
    Cia402State State { get; }

    /// <summary>状态变化事件</summary>
    event Action<Cia402State>? StateChanged;

    /// <summary>实时数据更新事件</summary>
    event Action<MotorRealtimeData>? DataUpdated;

    // ── 状态机迁移 ──────────────────────────────────────────

    /// <summary>启动时配置 4 路 TPDO 映射</summary>
    Task<bool> ConfigureTpdoAsync(CancellationToken ct = default);

    /// <summary>清除 4 路 TPDO 和 4 路 RPDO 配置</summary>
    Task<bool> ClearPdoConfigAsync(CancellationToken ct = default);

    Task<bool> EnableAsync(CancellationToken ct = default);
    Task<bool> DisableAsync(CancellationToken ct = default);
    Task<bool> FaultResetAsync(CancellationToken ct = default);
    Task<bool> QuickStopAsync(CancellationToken ct = default);
    Task<bool> WriteControlWordAsync(ushort controlWord, CancellationToken ct = default);

    // ── 运动控制 ────────────────────────────────────────────

    /// <summary>设置目标速度 (rpm)，模式 ProfileVelocity</summary>
    Task<bool> SetVelocityAsync(int rpm, CancellationToken ct = default);

    /// <summary>立即停止（速度设为 0）</summary>
    Task<bool> StopAsync(CancellationToken ct = default);

    /// <summary>设置操作模式</summary>
    Task<bool> SetModeAsync(Cia402Mode mode, CancellationToken ct = default);

    /// <summary>设置目标位置并触发运动（Profile Position 模式）</summary>
    Task<bool> SetPositionAsync(int targetPulse, CancellationToken ct = default);

    /// <summary>设置位置模式运动速度 (rpm)，写 0x6081 Profile Velocity</summary>
    Task<bool> SetProfileVelocityAsync(int rpm, CancellationToken ct = default);

    /// <summary>设置位置模式加速时间 (ms)，写 0x6083 Profile Acceleration</summary>
    Task<bool> SetProfileAccelAsync(int ms, CancellationToken ct = default);

    /// <summary>设置位置模式减速时间 (ms)，写 0x6084 Profile Deceleration</summary>
    Task<bool> SetProfileDecelAsync(int ms, CancellationToken ct = default);

    /// <summary>设置目标转矩 (×0.1% 额定转矩)</summary>
    Task<bool> SetTorqueAsync(int torque01Pct, CancellationToken ct = default);

    /// <summary>设置力矩模式最大速度限制 (rpm)，写 0x201A</summary>
    Task<bool> SetTorqueMaxSpeedAsync(int rpm, CancellationToken ct = default);

    /// <summary>设置加减速时间 (ms)，写 0x6087</summary>
    Task<bool> SetTorqueRampAsync(int ms, CancellationToken ct = default);

    // ── 速度模式加减速 ───────────────────────────────────────

    /// <summary>设置速度模式加速时间 (ms)，写 0x6083</summary>
    Task<bool> SetVelocityAccelAsync(int ms, CancellationToken ct = default);

    /// <summary>设置速度模式减速时间 (ms)，写 0x6084</summary>
    Task<bool> SetVelocityDecelAsync(int ms, CancellationToken ct = default);

    // ── 回零模式 ────────────────────────────────────────────

    /// <summary>堵转回零：0x6098=0x1F，触发后轮询 0x6041 bit15 完成</summary>
    Task<bool> HomingBlockingAsync(int timeoutSeconds, CancellationToken ct = default);

    /// <summary>记录当前位置为原点：0x6098=0x23，立即完成</summary>
    Task<bool> HomingSetCurrentAsync(CancellationToken ct = default);
    Task<bool> SetHomingParam2034Async(int value, CancellationToken ct = default);

    // ── 设备信息 ────────────────────────────────────────────

    /// <summary>读取固件版本号（SDO 0x300B:00），只需读取一次</summary>
    Task<string> ReadFirmwareVersionAsync(CancellationToken ct = default);

    // ── 读取加减速参数 ────────────────────────────────────────

    /// <summary>读取速度模式加速时间 (ms)，读 0x201C:00</summary>
    Task<int?> ReadVelocityAccelAsync(CancellationToken ct = default);

    /// <summary>读取速度模式减速时间 (ms)，读 0x201D:00</summary>
    Task<int?> ReadVelocityDecelAsync(CancellationToken ct = default);

    /// <summary>读取位置模式加速时间 (ms)，读 0x6083:00</summary>
    Task<int?> ReadProfileAccelAsync(CancellationToken ct = default);

    /// <summary>读取位置模式减速时间 (ms)，读 0x6084:00</summary>
    Task<int?> ReadProfileDecelAsync(CancellationToken ct = default);
}

/// <summary>电机实时数据快照（对应旧项目 4 路 TPDO）</summary>
public record MotorRealtimeData
{
    // TPDO1 (0x180+id): 0x3000速度 | 0x3001绝对位置 | 0x3004转矩
    public short  ActualVelocity   { get; init; }  // rpm (Int16)
    public int    AbsolutePosition { get; init; }  // counts (Int32)
    public short  ActualTorque     { get; init; }  // (Int16)

    // TPDO2 (0x280+id): 0x3005电流 | 0x3009母线电压 | 0x300A报警码
    public short  ActualCurrent    { get; init; }  // ×0.1A (Int16)
    public ushort BusVoltage       { get; init; }  // (UInt16)
    public uint   AlarmCode        { get; init; }  // (UInt32)

    // TPDO3 (0x380+id): 0x300D线圈温度 | 0x300E模块温度 | 0x300F第二编码器
    public ushort CoilTemperature  { get; init; }  // (UInt16)
    public ushort ModuleTemperature{ get; init; }  // (UInt16)
    public uint   Encoder2Position { get; init; }  // (UInt32)

    // TPDO4 (0x480+id): 0x6041状态字 | 0x6061模式显示 | 0x6064用户位置
    public ushort     StatusWord      { get; init; }
    public Cia402State State          { get; init; }
    public byte       ActualMode      { get; init; }  // 0x6061
    public int        UserPosition    { get; init; }  // counts (Int32)

    // SDO读取字段
    public int        InternalEncoder { get; init; }  // 0x3008 内部编码器 (Int32)

    public DateTime Timestamp { get; init; } = DateTime.Now;

    public static MotorRealtimeData Empty { get; } = new();
}
