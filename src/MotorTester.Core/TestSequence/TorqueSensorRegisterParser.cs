namespace MotorTester.Core.TestSequence;

public sealed record TorqueSensorTelemetry(double Torque, double Speed, double Power);

public static class TorqueSensorRegisterParser
{
    public const ushort DefaultStartAddress = 0x0000;
    public const ushort DefaultRegisterCount = 6;
    public const ushort DefaultTorqueSetRegister = 0x1E00;

    public static TorqueSensorTelemetry Parse(IReadOnlyList<ushort> registers)
    {
        if (registers.Count < DefaultRegisterCount)
            throw new ArgumentException($"Expected at least {DefaultRegisterCount} registers, got {registers.Count}.");

        return new TorqueSensorTelemetry(
            ToEngineeringValue(registers[0], registers[1]),
            ToEngineeringValue(registers[2], registers[3]),
            ToEngineeringValue(registers[4], registers[5]));
    }

    private static double ToEngineeringValue(ushort integerPart, ushort decimalDigits)
    {
        var digits = Math.Clamp((int)decimalDigits, 0, 6);
        return integerPart / Math.Pow(10, digits);
    }
}
