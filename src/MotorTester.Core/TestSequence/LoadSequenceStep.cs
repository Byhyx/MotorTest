namespace MotorTester.Core.TestSequence;

/// <summary>负载序列中的单个步骤</summary>
public class LoadSequenceStep
{
    public int    StepIndex    { get; set; }   // 1-based
    public byte   SlaveId      { get; set; } = 1; // Modbus 从站 ID
    public ushort Register     { get; set; }   // Modbus 寄存器地址
    public ushort Value        { get; set; }   // 写入值
    public int    DurationS    { get; set; }   // 持续时间（秒）
    public string Description  { get; set; } = "";
}
