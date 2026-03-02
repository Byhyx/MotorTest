namespace MotorTester.Core.PowerCycle;

/// <summary>上下电测试配置</summary>
public class PowerCycleConfig
{
    public byte   NodeId              { get; set; } = 1;
    public byte[] PowerOffCommand     { get; set; } = [];
    public byte[] PowerOnCommand      { get; set; } = [];
    public int    PowerOffDelayS      { get; set; } = 5;
    public int    LoopCount           { get; set; } = 10;

    // ── 速度模式参数 ──────────────────────────────────────────
    public int    VelocityRpm         { get; set; } = 100;
    public int    VelocityAccelMs     { get; set; } = 200;
    public int    VelocityDecelMs     { get; set; } = 200;
    public int    RunDurationMs       { get; set; } = 3000;

    // ── 延时参数 ──────────────────────────────────────────────
    public int    AfterEnableDelayMs  { get; set; } = 500;
    public int    AfterDisableDelayMs { get; set; } = 500;
    public int    TpdoSnapshotDelayMs { get; set; } = 500;  // 保留，用于使能后等待数据稳定

    // ── 记录参数 ──────────────────────────────────────────────
    public List<string> RecordFields   { get; set; } = [];
    public List<string> CompareFields { get; set; } = [];  // 需要计算差值的字段
    public string RecordFilePath       { get; set; } = "";
}
