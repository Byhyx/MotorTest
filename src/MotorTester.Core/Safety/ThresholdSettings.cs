namespace MotorTester.Core.Safety;

/// <summary>统一阈值配置（供各测试流程复用）。</summary>
public class ThresholdSettings
{
    /// <summary>电流阈值（A），超过报警。</summary>
    public double CurrentThresholdA { get; set; } = 10.0;

    /// <summary>转矩阈值（%），超过报警。</summary>
    public double TorqueThresholdPct { get; set; } = 80.0;

    /// <summary>线圈温度阈值（℃），超过报警。</summary>
    public double CoilTemperatureThresholdC { get; set; } = 70.0;

    /// <summary>模块温度阈值（℃），超过报警。</summary>
    public double ModuleTemperatureThresholdC { get; set; } = 70.0;

    /// <summary>母线电压下限（V），低于报警。</summary>
    public double VoltageMinThresholdV { get; set; } = 20.0;

    /// <summary>母线电压上限（V），超过报警。</summary>
    public double VoltageMaxThresholdV { get; set; } = 60.0;
}

