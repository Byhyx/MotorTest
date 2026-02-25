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
    public int TargetSpeedRpm { get; set; } = 1000;
    public int RunTimeS { get; set; } = 5;
    public int StopTimeS { get; set; } = 3;
    public int LoopCount { get; set; } = 0;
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
