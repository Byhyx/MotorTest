namespace MotorTester.Core.TestSequence;

/// <summary>负载序列中的单个步骤</summary>
public class LoadSequenceStep
{
    public int    StepIndex    { get; set; }   // 1-based
    public byte   SlaveId      { get; set; } = 2; // Modbus 从站 ID
    public ushort Register     { get; set; }   // Modbus 寄存器地址
    public ushort Value        { get; set; }   // 写入值
    public double? TargetTorqueNm { get; set; }   // 目标扭矩（Nm），有值时优先按量程表查表
    public double DurationHours { get; set; } = 0.01;   // 持续时间（小时）
    public string Description  { get; set; } = "";
}
