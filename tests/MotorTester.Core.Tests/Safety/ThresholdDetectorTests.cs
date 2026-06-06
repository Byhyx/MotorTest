using MotorTester.Core.Abstractions;
using MotorTester.Core.Safety;

namespace MotorTester.Core.Tests.Safety;

public class ThresholdDetectorTests
{
    private readonly ThresholdDetector _detector = new();

    [Fact]
    public void Detect_ShouldReturnCurrentViolation_WhenCurrentExceedsThreshold()
    {
        var data = new MotorRealtimeData
        {
            ActualCurrent = 150, // 15.0A
            ActualTorque = 200,
            CoilTemperature = 30,
            ModuleTemperature = 35,
            BusVoltage = 48
        };

        var settings = new ThresholdSettings { CurrentThresholdA = 10.0 };

        var violation = _detector.Detect(data, settings);

        Assert.NotNull(violation);
        Assert.Equal("Current", violation!.Type);
        Assert.Equal("电流", violation.DisplayName);
    }

    [Fact]
    public void Detect_ShouldReturnVoltageLowViolation_WhenVoltageBelowThreshold()
    {
        var data = new MotorRealtimeData
        {
            ActualCurrent = 10,
            ActualTorque = 100,
            CoilTemperature = 20,
            ModuleTemperature = 20,
            BusVoltage = 10
        };

        var settings = new ThresholdSettings
        {
            CurrentThresholdA = 20,
            TorqueThresholdPct = 90,
            CoilTemperatureThresholdC = 100,
            VoltageMinThresholdV = 20,
            VoltageMaxThresholdV = 60
        };

        var violation = _detector.Detect(data, settings);

        Assert.NotNull(violation);
        Assert.Equal("BusVoltageLow", violation!.Type);
        Assert.Equal(ThresholdDirection.Below, violation.Direction);
    }

    [Fact]
    public void Detect_ShouldReturnNull_WhenAllValuesWithinThreshold()
    {
        var data = new MotorRealtimeData
        {
            ActualCurrent = 20, // 2.0A
            ActualTorque = 100, // 10%
            CoilTemperature = 30,
            ModuleTemperature = 32,
            BusVoltage = 48
        };

        var settings = new ThresholdSettings
        {
            CurrentThresholdA = 10,
            TorqueThresholdPct = 80,
            CoilTemperatureThresholdC = 70,
            VoltageMinThresholdV = 20,
            VoltageMaxThresholdV = 60
        };

        var violation = _detector.Detect(data, settings);

        Assert.Null(violation);
    }
}

