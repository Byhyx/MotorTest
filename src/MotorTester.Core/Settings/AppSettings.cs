using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;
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
    public int SdoMaxConcurrentTransactions { get; set; } = 2;
    public int SdoInterFrameGapMs { get; set; } = 1;
    public int SdoSameNodeGapMs { get; set; } = 10;
    public int SdoWriteBurstBeforeRead { get; set; } = 5;
    public int HeartbeatTimeoutMs { get; set; } = 3000;
    public byte DefaultNodeId { get; set; } = 1;
    public string DefaultSdoIndex { get; set; } = "1000";
    public string DefaultSdoSub { get; set; } = "00";
    public bool AutoConfigureTpdo { get; set; } = true;
}

public class SdoTelemetrySettings
{
    public int FastIntervalMs { get; set; } = 100;
    public int SlowIntervalMs { get; set; } = 1000;
    public int StaleAfterMs { get; set; } = 1000;

    public List<string> FastAddresses { get; set; } =
    [
        "0x3000:00", // ActualVelocity
        "0x3001:00", // AbsolutePosition
        "0x3004:00", // ActualTorque
        "0x3005:00", // ActualCurrent
        "0x3009:00", // BusVoltage
        "0x300A:00", // AlarmCode
        "0x300F:00", // Encoder2Position
        "0x3008:00", // InternalEncoder
        "0x6041:00", // StatusWord
        "0x6064:00", // UserPosition
    ];

    public List<string> SlowAddresses { get; set; } =
    [
        "0x300D:00", // CoilTemperature
        "0x300E:00", // ModuleTemperature
        "0x6061:00", // ActualMode
    ];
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
    public VelocityMotionMode VelocityMotionMode { get; set; } = VelocityMotionMode.Bidirectional;
    public int VelocityAccelMs { get; set; } = 200;
    public int VelocityDecelMs { get; set; } = 200;

    // 位置模式参数
    public int PositionA { get; set; } = 10000;
    public int PositionB { get; set; } = -10000;
    public int PositionWindow { get; set; } = 50;
    public int ProfileVelocity { get; set; } = 500;
    public int AccelMs { get; set; } = 200;
    public int DecelMs { get; set; } = 200;

    // 力矩模式参数
    public int TargetTorque { get; set; } = 500;
    public int TorqueMaxSpeed { get; set; } = 1000;
    public int TorqueRampMs { get; set; } = 200;

    // 公共参数
    public int StopTimeS { get; set; } = 3;
    public double RunDurationHours { get; set; } = 1.0;

    // 阈值参数
    public double CurrentThreshold { get; set; } = 10.0;
    public double TorqueThreshold { get; set; } = 80.0;
    public double TemperatureThreshold { get; set; } = 70.0;
    public double VoltageMinThreshold { get; set; } = 20.0;
    public double VoltageMaxThreshold { get; set; } = 60.0;

    // 采集参数
    public int CollectionTimeS { get; set; } = 60;
    public string RecordDirectory { get; set; } = "TestLogs";
    public List<string> RecordFields { get; set; } = [];

    // 带载序列参数
    public bool ModbusEnabled { get; set; } = false;
    public byte ModbusSlaveId { get; set; } = 1;
    public bool DynamometerEnabled { get; set; } = false;
    public bool SensorEnabled { get; set; } = false;
    public byte DynamometerSlaveId { get; set; } = 2;
    public byte SensorSlaveId { get; set; } = 1;
    public ushort DynamometerTorqueRegister { get; set; } = 0x1E00;
    public ushort SensorStartRegister { get; set; } = 0x0000;
    public ushort SensorRegisterCount { get; set; } = 6;
}

public class RelayModuleSettings
{
    public bool Enabled { get; set; } = false;
    public byte SlaveId { get; set; } = 1;
    public ushort StartRegister { get; set; } = 0;
    public ushort Quantity { get; set; } = 1;
    public ushort OffValue { get; set; } = 0;
    public ushort OnValue { get; set; } = 1;
    public int OffDelayMs { get; set; } = 5000;
}

public class PeripheralSettings
{
    public RelayModuleSettings RelayModule { get; set; } = new();
    public DynamometerTableSettings Dynamometer { get; set; } = new();
}

public class DynamometerTableSettings
{
    public int MaxStep { get; set; } = 255;
    public double RangeMaxNm { get; set; } = 50;
    public int CalibrationSettleDelayMs { get; set; } = 200;
    public double TargetTorqueNm { get; set; } = 0;
    public string RangeTablePath { get; set; } = string.Empty;
}

public class UiSettings
{
    public int ChartMaxPoints { get; set; } = 800;
    public int LogMaxLines { get; set; } = 10000;
    public int ChartSampleIntervalMs { get; set; } = 50;
    public int ChartRefreshIntervalMs { get; set; } = 33;
    public int ChartStatIntervalMs { get; set; } = 250;
    public int ChartAutoFitIntervalMs { get; set; } = 100;
    public double ChartPointDensity { get; set; } = 1.3;
}

public class MotorControlSettings
{
    public int TargetVelocity { get; set; } = 100;
    public int VelAccelMs { get; set; } = 200;
    public int VelDecelMs { get; set; } = 200;
    public int VelCycleForwardMs { get; set; } = 2000;
    public int VelCycleReverseMs { get; set; } = 2000;
    public int VelCycleStopMs { get; set; } = 500;
    public int VelCycleLoops { get; set; } = 0;
    public int PositionA { get; set; } = 10000;
    public int PositionB { get; set; } = -10000;
    public int PositionWindow { get; set; } = 50;
    public int LoopCount { get; set; } = 0;
    public int ProfileVelocity { get; set; } = 500;
    public int CycleAccelMs { get; set; } = 200;
    public int CycleDecelMs { get; set; } = 200;
    public int HomingParam2034 { get; set; } = 0;
    public int HomingTimeout { get; set; } = 30;
    public int TargetTorque { get; set; } = 500;
    public int MaxSpeedRpm { get; set; } = 1000;
    public int TorqueAccelMs { get; set; } = 200;
}

public class PowerCycleSettings
{
    // Modbus 连接
    public string ModbusPortName { get; set; } = "COM2";
    public int ModbusBaudRate { get; set; } = 9600;
    public string ModbusParity { get; set; } = "None";
    public int ModbusDataBits { get; set; } = 8;
    public float ModbusStopBits { get; set; } = 1;
    public int ModbusTimeoutMs { get; set; } = 1000;

    // 测试参数
    public int LoopCount { get; set; } = 10;

    // 速度模式参数
    public int VelocityRpm { get; set; } = 100;
    public int VelocityAccelMs { get; set; } = 200;
    public int VelocityDecelMs { get; set; } = 200;
    public int RunDurationMs { get; set; } = 3000;

    // 位置模式参数
    public int PositionVelocity { get; set; } = 100;
    public int PositionAccelMs { get; set; } = 200;
    public int PositionDecelMs { get; set; } = 200;

    // 延时参数
    public int AfterEnableDelayMs { get; set; } = 500;
    public int AfterDisableDelayMs { get; set; } = 500;
}

public class AppSettings
{
    public ConnectionSettings Connection { get; set; } = new();
    public ProtocolSettings Protocol { get; set; } = new();
    public SdoTelemetrySettings SdoTelemetry { get; set; } = new();
    public MileageSettings Mileage { get; set; } = new();
    public TestSequenceSettings TestSequence { get; set; } = new();
    public PeripheralSettings Peripheral { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public MotorControlSettings MotorControl { get; set; } = new();
    public PowerCycleSettings PowerCycle { get; set; } = new();
    public MultiNodeLinkageConfig MultiNodeLinkage { get; set; } = new();
    public ProtocolTimings ProtocolTimings { get; set; } = new();
}
