using MotorTester.Core.Abstractions;

namespace MotorTester.Core.TestSequence;

public static class TorqueSensorRegisterParser
{
    public const ushort DefaultStartAddress = 0x0000;
    public const ushort DefaultRegisterCount = 6;
    public const ushort DefaultTorqueSetRegister = 0x1E00;
    private const int SensorDecimalCodeBase = 4;

    public static TorqueSensorReading Parse(IReadOnlyList<ushort> registers)
    {
        if (registers.Count < DefaultRegisterCount)
            throw new ArgumentException($"Expected at least {DefaultRegisterCount} registers, got {registers.Count}.");

        return new TorqueSensorReading(
            ToEngineeringValue(registers[0], registers[1]),
            ToEngineeringValue(registers[2], registers[3]),
            ToEngineeringValue(registers[4], registers[5]));
    }

    private static double ToEngineeringValue(ushort integerPart, ushort decimalCode)
    {
        var digits = Math.Clamp(SensorDecimalCodeBase - (int)decimalCode, 0, 6);
        return integerPart / Math.Pow(10, digits);
    }
}
