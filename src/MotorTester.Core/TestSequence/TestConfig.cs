namespace MotorTester.Core.TestSequence;

/// <summary>耐久测试模式</summary>
public enum TestMode
{
    /// <summary>速度模式（正反转循环）</summary>
    Velocity,
    /// <summary>位置模式（往复运动）</summary>
    Position,
    /// <summary>力矩模式</summary>
    Torque
}

/// <summary>阈值报警数据</summary>
public record ThresholdAlarm(string Type, double Value, double Threshold);

/// <summary>耐久测试配置参数</summary>
public class TestConfig
{
    // ── 模式选择 ─────────────────────────────────────────────
    /// <summary>测试模式</summary>
    public TestMode Mode { get; set; } = TestMode.Velocity;

    // ── 速度模式参数（沿用 VelocityCycleEngine）─────────────
    /// <summary>速度模式转速 (rpm)</summary>
    public int VelocityRpm { get; set; } = 100;
    /// <summary>正转持续时间 (ms)</summary>
    public int ForwardMs { get; set; } = 2000;
    /// <summary>反转持续时间 (ms)</summary>
    public int ReverseMs { get; set; } = 2000;
    /// <summary>换向停止时间 (ms)</summary>
    public int VelStopMs { get; set; } = 500;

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
    public short TargetTorque { get; set; } = 500;
    /// <summary>力矩模式最大速度限制 (rpm)</summary>
    public int TorqueMaxSpeed { get; set; } = 1000;
    /// <summary>转矩斜坡时间 (ms)</summary>
    public int TorqueRampMs { get; set; } = 200;

    // ── 公共参数 ────────────────────────────────────────────
    /// <summary>停止等待时间 (秒)</summary>
    public int StopTimeS { get; set; } = 3;
    /// <summary>循环次数，0 = 无限循环</summary>
    public int LoopCount { get; set; } = 0;

    // ── 阈值参数 ────────────────────────────────────────────
    /// <summary>电流阈值 (A)</summary>
    public double CurrentThreshold { get; set; } = 10.0;
    /// <summary>转矩阈值 (%)</summary>
    public double TorqueThreshold { get; set; } = 80.0;
    /// <summary>温度阈值 (℃)</summary>
    public double TemperatureThreshold { get; set; } = 70.0;
    /// <summary>母线电压最小阈值 (V)，低于此值报警</summary>
    public double VoltageMinThreshold { get; set; } = 20.0;
    /// <summary>母线电压最大阈值 (V)，超过此值报警</summary>
    public double VoltageMaxThreshold { get; set; } = 60.0;

    // ── 采集参数 ────────────────────────────────────────────
    /// <summary>数据采集时间 (秒)，0 = 不采集</summary>
    public int CollectionTimeS { get; set; } = 60;

    /// <summary>数据记录文件路径（空则不记录）</summary>
    public string RecordFilePath { get; set; } = string.Empty;
}
