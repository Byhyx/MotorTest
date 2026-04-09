namespace MotorTester.Core.Peripherals;

/// <summary>
/// Single calibration point in dynamometer lookup table (step -> torque Nm).
/// </summary>
public readonly record struct DynamometerTorquePoint(byte Step, double TorqueNm);
