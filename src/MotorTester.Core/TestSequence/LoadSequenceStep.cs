using MotorTester.Core.Protocols;

namespace MotorTester.Core.TestSequence;

/// <summary>负载序列中的单个步骤</summary>
public class LoadSequenceStep
{
    public int StepIndex { get; set; } // 1-based
    public TestMode? Mode { get; set; } // 空值表示沿用全局模式
    public byte SlaveId { get; set; } = 2; // Modbus 从站 ID
    public ushort Register { get; set; } // Modbus 寄存器地址
    public ushort Value { get; set; } // 写入值
    public double? TargetTorqueNm { get; set; } // 目标扭矩（Nm），有值时优先按量程表查表
    public double DurationHours { get; set; } = 0.01; // 持续时间（小时）
    public string Description { get; set; } = "";

    // 速度模式参数（空值表示沿用全局配置）
    public int? VelocityRpm { get; set; }
    public VelocityMotionMode? VelocityMotionMode { get; set; }
    public double? VelocityForwardSeconds { get; set; }
    public double? VelocityReverseSeconds { get; set; }
    public int? VelocityStopMs { get; set; }
    public int? VelocityAccelMs { get; set; }
    public int? VelocityDecelMs { get; set; }

    // 位置模式参数（空值表示沿用全局配置）
    public int? PositionA { get; set; }
    public int? PositionB { get; set; }
    public int? PositionWindow { get; set; }
    public int? ProfileVelocity { get; set; }
    public int? AccelMs { get; set; }
    public int? DecelMs { get; set; }

    // 力矩模式参数（空值表示沿用全局配置）
    public int? MotorTargetTorque { get; set; }
    public int? MotorTorqueMaxSpeed { get; set; }
    public int? MotorTorqueRampMs { get; set; }

    public string ModeText => Mode?.ToString() ?? "Global";

    public string ParameterSummary
    {
        get
        {
            return Mode switch
            {
                TestMode.Velocity => BuildVelocitySummary(),
                TestMode.Position => BuildPositionSummary(),
                TestMode.Torque => BuildTorqueSummary(),
                _ => "沿用全局参数",
            };
        }
    }

    private string BuildVelocitySummary()
    {
        var motion = VelocityMotionMode?.ToString() ?? "-";
        return $"rpm={FormatInt(VelocityRpm)} motion={motion} fwd={FormatDouble(VelocityForwardSeconds)} rev={FormatDouble(VelocityReverseSeconds)} stop={FormatInt(VelocityStopMs)} acc/dec={FormatInt(VelocityAccelMs)}/{FormatInt(VelocityDecelMs)}";
    }

    private string BuildPositionSummary()
    {
        return $"A/B={FormatInt(PositionA)}/{FormatInt(PositionB)} win={FormatInt(PositionWindow)} vel={FormatInt(ProfileVelocity)} acc/dec={FormatInt(AccelMs)}/{FormatInt(DecelMs)}";
    }

    private string BuildTorqueSummary()
    {
        return $"target={FormatInt(MotorTargetTorque)} max={FormatInt(MotorTorqueMaxSpeed)} ramp={FormatInt(MotorTorqueRampMs)}";
    }

    private static string FormatInt(int? value) => value?.ToString() ?? "-";
    private static string FormatDouble(double? value) => value?.ToString("F2") ?? "-";
}
