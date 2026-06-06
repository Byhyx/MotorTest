using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Safety;

/// <summary>统一阈值检测器。</summary>
public sealed class ThresholdDetector
{
    public ThresholdViolation? Detect(MotorRealtimeData data, ThresholdSettings settings)
    {
        double currentA = data.ActualCurrent * 0.1;
        if (currentA > settings.CurrentThresholdA)
            return new ThresholdViolation("Current", "电流", currentA, settings.CurrentThresholdA, ThresholdDirection.Above);

        double torquePct = data.ActualTorque / 10.0;
        if (torquePct > settings.TorqueThresholdPct)
            return new ThresholdViolation("Torque", "转矩", torquePct, settings.TorqueThresholdPct, ThresholdDirection.Above);

        if (data.CoilTemperature > settings.CoilTemperatureThresholdC)
            return new ThresholdViolation("CoilTemperature", "线圈温度", data.CoilTemperature, settings.CoilTemperatureThresholdC, ThresholdDirection.Above);

        if (data.ModuleTemperature > settings.ModuleTemperatureThresholdC)
            return new ThresholdViolation("ModuleTemperature", "模块温度", data.ModuleTemperature, settings.ModuleTemperatureThresholdC, ThresholdDirection.Above);

        // BusVoltage=0 视为数据未就绪，跳过检测。
        if (data.BusVoltage <= 0)
            return null;

        if (data.BusVoltage < settings.VoltageMinThresholdV)
            return new ThresholdViolation("BusVoltageLow", "母线电压", data.BusVoltage, settings.VoltageMinThresholdV, ThresholdDirection.Below);

        if (data.BusVoltage > settings.VoltageMaxThresholdV)
            return new ThresholdViolation("BusVoltageHigh", "母线电压", data.BusVoltage, settings.VoltageMaxThresholdV, ThresholdDirection.Above);

        return null;
    }
}

