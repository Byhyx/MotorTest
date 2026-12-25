using MotorTester.Core.Protocols;
using MotorTester.Core.TestSequence;

namespace MotorTester.Core.Settings;

public class TestSequenceSettings
{
    // 模式选择
    public TestMode Mode { get; set; } = TestMode.Velocity;

    // 速度模式参数
    public int VelocityRpm { get; set; } = 100;
    public double ForwardSeconds { get; set; } = 2.0;
    public double ReverseSeconds { get; set; } = 2.0;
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
    public int LoadSequenceCycles { get; set; } = 1;

    // EEPROM 测试
    public string EepromCsvPath { get; set; } = "";
    public int EepromLoopCount { get; set; } = 1;
    public bool EepromWriteParamsEnabled { get; set; } = true;
    public bool EepromZeroTestEnabled { get; set; } = false;
    public int EepromZeroTolerance { get; set; } = 100;
    public int EepromMoveVelocity { get; set; } = 100;
    public int EepromMoveDurationMs { get; set; } = 2000;

    // 阈值参数
    public double CurrentThreshold { get; set; } = 10.0;
    public double TorqueThreshold { get; set; } = 80.0;
    public double CoilTemperatureThreshold { get; set; } = 70.0;
    public double ModuleTemperatureThreshold { get; set; } = 70.0;
    public double VoltageMinThreshold { get; set; } = 20.0;
    public double VoltageMaxThreshold { get; set; } = 60.0;

    // 采集参数
    public int CollectionTimeS { get; set; } = 1;
    public string RecordFilePath { get; set; } = "";
    public List<string> RecordFields { get; set; } = [];
    public List<string> PowerCycleRecordFields { get; set; } = [];
    public int PowerRecoverRetryCount { get; set; } = 3;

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
