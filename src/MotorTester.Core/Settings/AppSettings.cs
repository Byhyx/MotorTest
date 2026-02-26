using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Settings;

public class ConnectionSettings
{
    public uint DeviceIndex { get; set; } = 0;
    public uint Channel { get; set; } = 0;
    public string BaudRate { get; set; } = "Baud500K";
}

public class ProtocolSettings
{
    public int SdoTimeoutMs { get; set; } = 5000;
    public int HeartbeatTimeoutMs { get; set; } = 3000;
}

public class MileageSettings
{
    public double WheelDiameterM { get; set; } = 0.2;
    public double GearRatio { get; set; } = 16;
    public int EncoderResolution { get; set; } = 32768;
}

public class TestSequenceSettings
{
    // 模式选择
    public TestMode Mode { get; set; } = TestMode.Velocity;

    // 速度模式参数
    public int VelocityRpm { get; set; } = 100;
    public int ForwardMs { get; set; } = 2000;
    public int ReverseMs { get; set; } = 2000;
    public int VelStopMs { get; set; } = 500;

    // 位置模式参数
    public int PositionA { get; set; } = 10000;
    public int PositionB { get; set; } = -10000;
    public int PositionWindow { get; set; } = 50;
    public int ProfileVelocity { get; set; } = 500;
    public int AccelMs { get; set; } = 200;
    public int DecelMs { get; set; } = 200;

    // 力矩模式参数
    public short TargetTorque { get; set; } = 500;
    public int TorqueMaxSpeed { get; set; } = 1000;
    public int TorqueRampMs { get; set; } = 200;

    // 公共参数
    public int StopTimeS { get; set; } = 3;
    public int LoopCount { get; set; } = 0;

    // 阈值参数
    public double CurrentThreshold { get; set; } = 10.0;
    public double TorqueThreshold { get; set; } = 80.0;
    public double TemperatureThreshold { get; set; } = 70.0;
    public double VoltageMinThreshold { get; set; } = 20.0;
    public double VoltageMaxThreshold { get; set; } = 60.0;

    // 采集参数
    public int CollectionTimeS { get; set; } = 60;
}

public class UiSettings
{
    public int ChartMaxPoints { get; set; } = 600;
    public int LogMaxLines { get; set; } = 10000;
    public int ChartSampleIntervalMs { get; set; } = 50;
}

public class AppSettings
{
    public ConnectionSettings Connection { get; set; } = new();
    public ProtocolSettings Protocol { get; set; } = new();
    public MileageSettings Mileage { get; set; } = new();
    public TestSequenceSettings TestSequence { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
}
