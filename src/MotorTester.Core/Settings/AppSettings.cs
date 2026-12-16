using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Settings;

public class ConnectionSettings
{
    public uint DeviceIndex { get; set; } = 0;
    public uint Channel { get; set; } = 0;
    public string BaudRate { get; set; } = "Baud500K";
    public string ModbusPortName { get; set; } = "COM2";
    public int ModbusBaudRate { get; set; } = 9600;
}

public class ProtocolSettings
{
    public int SdoTimeoutMs { get; set; } = 5000;
    public int SdoMaxConcurrentTransactions { get; set; } = 2;
    public int SdoInterFrameGapMs { get; set; } = 1;
    public int SdoSameNodeGapMs { get; set; } = 10;
    public int SdoWriteBurstBeforeRead { get; set; } = 5;
    public int WatchdogTimeoutMs { get; set; } = 1000;
    public byte WatchdogMasterId { get; set; } = 0x7F;
    public byte DefaultNodeId { get; set; } = 1;
    public string DefaultSdoIndex { get; set; } = "1000";
    public string DefaultSdoSub { get; set; } = "00";
    public bool AutoConfigureTpdo { get; set; } = false;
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
    public bool ChartSmoothDisplay { get; set; } = true;
    /// <summary>趋势图时间轴显示窗口（秒），0=显示全部缓冲数据</summary>
    public int ChartDisplayWindowSeconds { get; set; } = 0;

    /// <summary>数据采集页参数修改快捷区地址清单（按 parameters.csv 地址配置）</summary>
    public List<string> QuickParameterAddresses { get; set; } =
    [
        "0x2011", // 位置比例增益
        "0x2012", // 速度比例增益
        "0x2014", // 转矩比例增益
        "0x2016", // 速度检测滤波系数
        "0x2017", // 转矩滤波系数
        "0x2065", // 增益自适应开关
        "0x206A", // 速度环比例最大值
        "0x206B", // 速度环积分最小值
    ];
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
    /// <summary>位置往复端点停留（毫秒），0 = 不停留</summary>
    public int DwellMs { get; set; } = 0;
    public int HomingParam2034 { get; set; } = 0;
    public int HomingTimeout { get; set; } = 30;
    public int TargetTorque { get; set; } = 500;
    public int MaxSpeedRpm { get; set; } = 1000;
    public int TorqueAccelMs { get; set; } = 200;
}

public class StallTestSettings
{
    public int StallTorque { get; set; } = 50;
    public int MaxSpeed { get; set; } = 1000;
    public int TorqueTimeoutMs { get; set; } = 5000;
    public int CycleCount { get; set; } = 1;
    public int AlarmResetMaxCount { get; set; } = 3;
    public int CycleIntervalMs { get; set; } = 1000;
}

public class AppSettings
{
    public ConnectionSettings Connection { get; set; } = new();
    public ProtocolSettings Protocol { get; set; } = new();
    public SdoTelemetrySettings SdoTelemetry { get; set; } = new();
    public MileageSettings Mileage { get; set; } = new();
    public PeripheralSettings Peripheral { get; set; } = new();
    public UiSettings Ui { get; set; } = new();
    public MotorControlSettings MotorControl { get; set; } = new();
    public MultiNodeLinkageConfig MultiNodeLinkage { get; set; } = new();
    public ProtocolTimings ProtocolTimings { get; set; } = new();
    public TpdoMappingConfig TpdoMapping { get; set; } = new();
    public StallTestSettings StallTest { get; set; } = new();
}

