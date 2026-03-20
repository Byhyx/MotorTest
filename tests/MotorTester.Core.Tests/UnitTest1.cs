using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Tests;

public class TorqueSensorRegisterParserTests
{
    [Fact]
    public void Parse_ShouldConvert_IntegerAndDecimalDigits()
    {
        ushort[] registers =
        [
            0x0FA0, 0x0003,
            0x0300, 0x0004,
            0x0000, 0x0002
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(4.0, telemetry.Torque, 6);
        Assert.Equal(0.0768, telemetry.Speed, 6);
        Assert.Equal(0.0, telemetry.Power, 6);
    }

    [Fact]
    public void Parse_ShouldClamp_DecimalDigits_ToSix()
    {
        ushort[] registers =
        [
            1234, 10,
            1000, 7,
            2000, 6
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(0.001234, telemetry.Torque, 9);
        Assert.Equal(0.001, telemetry.Speed, 9);
        Assert.Equal(0.002, telemetry.Power, 9);
    }

    [Fact]
    public void Parse_ShouldThrow_WhenRegisterCountTooSmall()
    {
        ushort[] registers = [1, 2, 3, 4, 5];
        Assert.Throws<ArgumentException>(() => TorqueSensorRegisterParser.Parse(registers));
    }
}
