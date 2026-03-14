namespace MotorTester.Core.PowerCycle;

public enum PowerCycleMode { Velocity, Position }
public enum PositionMoveType { Relative, Absolute }

/// <summary>上下电测试配置</summary>
public class PowerCycleConfig
{
    public byte   NodeId              { get; set; } = 1;
    public byte[] PowerOffCommand     { get; set; } = [];
    public byte[] PowerOnCommand      { get; set; } = [];
    public int    PowerOffDelayS      { get; set; } = 5;
    public int    LoopCount           { get; set; } = 10;

    // ── 模式选择 ──────────────────────────────────────────────
    public PowerCycleMode Mode        { get; set; } = PowerCycleMode.Velocity;

    // ── 速度模式参数 ──────────────────────────────────────────
    public int    VelocityRpm         { get; set; } = 100;
    public int    VelocityAccelMs     { get; set; } = 200;
    public int    VelocityDecelMs     { get; set; } = 200;
    public int    RunDurationMs       { get; set; } = 3000;

    // ── 位置模式参数 ──────────────────────────────────────────
    public PositionMoveType PositionType { get; set; } = PositionMoveType.Relative;
    public int    TargetPosition      { get; set; } = 10000;
    public List<int> PositionList     { get; set; } = [];  // 绝对模式位置列表
    public int    PositionWindow      { get; set; } = 100;  // 到位窗口 counts
    public int    PositionVelocity    { get; set; } = 100;  // 位置模式速度 rpm
    public int    PositionAccelMs     { get; set; } = 200;  // 位置模式加速时间 ms
    public int    PositionDecelMs     { get; set; } = 200;  // 位置模式减速时间 ms

    // ── 延时参数 ──────────────────────────────────────────────
    public int    AfterEnableDelayMs  { get; set; } = 500;
    public int    AfterDisableDelayMs { get; set; } = 500;
    public int    TpdoSnapshotDelayMs { get; set; } = 500;

    // ── 记录参数 ──────────────────────────────────────────────
    public List<string> RecordFields   { get; set; } = [];
    public List<string> CompareFields { get; set; } = [];
    public string RecordFilePath       { get; set; } = "";
}
