using System.Text.Json.Serialization;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Protocols;
using MotorTester.Core.Safety;

namespace MotorTester.Core.TestSequence;

/// <summary>耐久测试模式</summary>
public enum TestMode
{
    /// <summary>速度模式（正反转循环/单方向持续旋转）</summary>
    Velocity,
    /// <summary>位置模式（往复运动）</summary>
    Position,
    /// <summary>力矩模式</summary>
    Torque,
    /// <summary>EEPROM 参数掉电保存测试</summary>
    Eeprom
}

/// <summary>耐久测试配置参数</summary>
public class TestConfig
{
    // ── 模式选择 ─────────────────────────────────────────────
    /// <summary>测试模式</summary>
    public TestMode Mode { get; set; } = TestMode.Velocity;

    // ── 速度模式参数（沿用 VelocityCycleEngine）─────────────
    /// <summary>速度模式转速 (rpm)</summary>
    public int VelocityRpm { get; set; } = 100;
    /// <summary>正转持续时间 (秒)</summary>
    public double ForwardSeconds { get; set; } = 2.0;
    /// <summary>反转持续时间 (秒)</summary>
    public double ReverseSeconds { get; set; } = 2.0;
    /// <summary>换向停止时间 (ms)</summary>
    public int VelStopMs { get; set; } = 500;
    /// <summary>速度模式运动方式</summary>
    public VelocityMotionMode VelocityMotionMode { get; set; } = VelocityMotionMode.Bidirectional;
    /// <summary>速度模式加速时间 (ms)</summary>
    public int VelocityAccelMs { get; set; } = 200;
    /// <summary>速度模式减速时间 (ms)</summary>
    public int VelocityDecelMs { get; set; } = 200;

    // ── 位置模式参数（沿用 PositionCycleEngine）────────────
    /// <summary>位置 A (counts)</summary>
    public int PositionA { get; set; } = 10000;
    /// <summary>位置 B (counts)</summary>
    public int PositionB { get; set; } = -10000;
    /// <summary>位置到位窗口 (counts)</summary>
    public int PositionWindow { get; set; } = 50;
    /// <summary>运动速度 (rpm)</summary>
    public int ProfileVelocity { get; set; } = 500;
    /// <summary>加速时间 (ms)</summary>
    public int AccelMs { get; set; } = 200;
    /// <summary>减速时间 (ms)</summary>
    public int DecelMs { get; set; } = 200;

    // ── 力矩模式参数 ────────────────────────────────────────
    /// <summary>目标转矩 (×0.1% 额定转矩)</summary>
    public int TargetTorque { get; set; } = 500;
    /// <summary>力矩模式最大速度限制 (rpm)</summary>
    public int TorqueMaxSpeed { get; set; } = 1000;
    /// <summary>转矩斜坡时间 (ms)</summary>
    public int TorqueRampMs { get; set; } = 200;

    // ── 公共参数 ────────────────────────────────────────────
    /// <summary>停止等待时间 (秒)</summary>
    public int StopTimeS { get; set; } = 3;
    /// <summary>运行时长（小时）</summary>
    public double RunDurationHours { get; set; } = 1.0;
    /// <summary>负载序列循环次数，0 = 无限循环</summary>
    public int LoadSequenceCycles { get; set; } = 1;

    // ── EEPROM 测试 ─────────────────────────────────────────
    /// <summary>EEPROM 测试参数 CSV 文件路径。</summary>
    public string EepromCsvPath { get; set; } = string.Empty;

    /// <summary>EEPROM 测试循环次数，0 = 无限循环。</summary>
    public int EepromLoopCount { get; set; } = 1;

    /// <summary>EEPROM 测试：是否执行“写入指定参数”测试。</summary>
    public bool EepromWriteParamsEnabled { get; set; } = true;

    /// <summary>EEPROM 测试：是否执行“记录零点”测试。</summary>
    public bool EepromZeroTestEnabled { get; set; } = false;

    /// <summary>EEPROM 记录零点测试允许的位置误差（±counts）。</summary>
    public int EepromZeroTolerance { get; set; } = 100;

    /// <summary>EEPROM 记录零点测试：零点校验通过后速度移动的转速 (rpm)。</summary>
    public int EepromMoveVelocity { get; set; } = 100;

    /// <summary>EEPROM 记录零点测试：速度移动时长 (ms)。</summary>
    public int EepromMoveDurationMs { get; set; } = 2000;

    // ── 阈值参数 ────────────────────────────────────────────
    /// <summary>电流阈值 (A)</summary>
    public double CurrentThreshold { get; set; } = 10.0;
    /// <summary>转矩阈值 (%)</summary>
    public double TorqueThreshold { get; set; } = 80.0;
    /// <summary>线圈温度阈值 (℃)</summary>
    public double CoilTemperatureThreshold { get; set; } = 70.0;
    /// <summary>模块温度阈值 (℃)</summary>
    public double ModuleTemperatureThreshold { get; set; } = 70.0;
    /// <summary>母线电压最小阈值 (V)，低于此值报警</summary>
    public double VoltageMinThreshold { get; set; } = 20.0;
    /// <summary>母线电压最大阈值 (V)，超过此值报警</summary>
    public double VoltageMaxThreshold { get; set; } = 60.0;

    // ── 采集参数 ────────────────────────────────────────────
    /// <summary>数据采集间隔 (秒)，最小 1</summary>
    public int CollectionTimeS { get; set; } = 1;

    /// <summary>记录字段（空表示记录全部默认字段）。</summary>
    public List<string> RecordFields { get; set; } = [];

    /// <summary>步骤末上下电记录字段（空表示不进行上下电记录）。</summary>
    public List<string> PowerCycleRecordFields { get; set; } = [];

    /// <summary>上下电后恢复激活+使能的重试次数，最小 1。</summary>
    public int PowerRecoverRetryCount { get; set; } = 3;

    /// <summary>数据记录文件路径（空则不记录）</summary>
    public string RecordFilePath { get; set; } = string.Empty;

    /// <summary>CANopen 节点 ID（用于按需读取 SDO 字段，例如内部编码器 0x3008）。</summary>
    public byte NodeId { get; set; } = 1;

    // ── Modbus 带载测试 ──────────────────────────────────────
    /// <summary>是否启用 Modbus 带载序列</summary>
    public bool ModbusEnabled { get; set; } = false;

    /// <summary>Modbus 从站 ID</summary>
    public byte ModbusSlaveId { get; set; } = 1;

    /// <summary>负载序列步骤列表（由 CSV 加载）</summary>
    public List<LoadSequenceStep> LoadSteps { get; set; } = [];

    /// <summary>是否启用测功机（默认从站2，写寄存器）</summary>
    public bool DynamometerEnabled { get; set; } = false;

    /// <summary>是否启用扭矩传感器（默认从站1，读寄存器）</summary>
    public bool SensorEnabled { get; set; } = false;

    /// <summary>测功机从站 ID</summary>
    public byte DynamometerSlaveId { get; set; } = 2;

    /// <summary>扭矩传感器从站 ID</summary>
    public byte SensorSlaveId { get; set; } = 1;

    /// <summary>测功机扭矩设定寄存器地址（默认 0x1E00）</summary>
    public ushort DynamometerTorqueRegister { get; set; } = 0x1E00;

    /// <summary>扭矩传感器读取起始寄存器地址（默认 0x0000）</summary>
    public ushort SensorStartRegister { get; set; } = 0x0000;

    /// <summary>扭矩传感器读取寄存器数量（默认 6）</summary>
    public ushort SensorRegisterCount { get; set; } = 6;

    /// <summary>是否启用继电器模块。</summary>
    public bool RelayEnabled { get; set; } = false;

    /// <summary>继电器配置（步骤末上下电记录流程使用）。</summary>
    public RelayModuleConfig RelayModule { get; set; } = new();

    /// <summary>用户设定扭矩值 (Nm)，按采集间隔写入 CSV 设定扭矩列。</summary>
    public double? UserSetTorqueNm { get; set; }

    /// <summary>运行时用的测功机量程表（目标扭矩查表）；不参与配置文件序列化。</summary>
    [JsonIgnore]
    public List<DynamometerTorquePoint> DynamometerTorqueTable { get; set; } = [];

    [JsonIgnore]
    public ThresholdSettings Thresholds => new()
    {
        CurrentThresholdA = CurrentThreshold,
        TorqueThresholdPct = TorqueThreshold,
        CoilTemperatureThresholdC = CoilTemperatureThreshold,
        ModuleTemperatureThresholdC = ModuleTemperatureThreshold,
        VoltageMinThresholdV = VoltageMinThreshold,
        VoltageMaxThresholdV = VoltageMaxThreshold,
    };
}
