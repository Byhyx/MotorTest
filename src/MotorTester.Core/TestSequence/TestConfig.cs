namespace MotorTester.Core.TestSequence;

/// <summary>耐久测试配置参数</summary>
public class TestConfig
{
    /// <summary>目标速度 (rpm)</summary>
    public int TargetSpeedRpm { get; set; } = 1000;

    /// <summary>运行时间 (秒)</summary>
    public int RunTimeS { get; set; } = 5;

    /// <summary>停止等待时间 (秒)</summary>
    public int StopTimeS { get; set; } = 3;

    /// <summary>循环次数，0 = 无限循环</summary>
    public int LoopCount { get; set; } = 0;

    /// <summary>数据记录文件路径（空则不记录）</summary>
    public string RecordFilePath { get; set; } = string.Empty;
}
