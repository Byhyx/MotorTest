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

        Assert.Equal(400.0, telemetry.Torque, 6);
        Assert.Equal(768.0, telemetry.Speed, 6);
        Assert.Equal(0.0, telemetry.Power, 6);
    }

    [Fact]
    public void Parse_ShouldTreat_CodeFour_AsInteger()
    {
        ushort[] registers =
        [
            1234, 4,
            1000, 4,
            2000, 4
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(1234.0, telemetry.Torque, 6);
        Assert.Equal(1000.0, telemetry.Speed, 6);
        Assert.Equal(2000.0, telemetry.Power, 6);
    }

    [Fact]
    public void Parse_ShouldThrow_WhenRegisterCountTooSmall()
    {
        ushort[] registers = [1, 2, 3, 4, 5];
        Assert.Throws<ArgumentException>(() => TorqueSensorRegisterParser.Parse(registers));
    }

    [Fact]
    public void Parse_ShouldMatch_FieldSample_Frame()
    {
        ushort[] registers =
        [
            0x0012, 0x0003,
            0x0000, 0x0004,
            0x0000, 0x0004
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(1.8, telemetry.Torque, 6);
        Assert.Equal(0.0, telemetry.Speed, 6);
        Assert.Equal(0.0, telemetry.Power, 6);
    }

    [Fact]
    public void Parse_ShouldScale_SpeedAndPower_WithSameRule()
    {
        ushort[] registers =
        [
            0x0012, 0x0003,
            0x0014, 0x0004,
            0x0008, 0x0004
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(1.8, telemetry.Torque, 6);
        Assert.Equal(20.0, telemetry.Speed, 6);
        Assert.Equal(8.0, telemetry.Power, 6);
    }

    [Fact]
    public void Parse_ShouldMatch_FieldSample_Frame_0420_030014000400080004()
    {
        ushort[] registers =
        [
            0x0028, 0x0003,
            0x0014, 0x0004,
            0x0008, 0x0004
        ];

        var telemetry = TorqueSensorRegisterParser.Parse(registers);

        Assert.Equal(4.0, telemetry.Torque, 6);
        Assert.Equal(20.0, telemetry.Speed, 6);
        Assert.Equal(8.0, telemetry.Power, 6);
    }
}
