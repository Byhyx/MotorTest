namespace MotorTester.Core.Protocols;

/// <summary>CIA402 对象字典地址常量</summary>
public static class Cia402ObjectDictionary
{
    // ── CIA402 标准对象 ──────────────────────────────────────
    public static readonly OdAddress ControlWord = new(0x6040, 0x00);
    public static readonly OdAddress StatusWord = new(0x6041, 0x00);
    public static readonly OdAddress OperationMode = new(0x6060, 0x00);
    public static readonly OdAddress ModeDisplay = new(0x6061, 0x00);
    public static readonly OdAddress UserPosition = new(0x6064, 0x00);
    public static readonly OdAddress TargetTorque = new(0x6071, 0x00);
    public static readonly OdAddress TargetPosition = new(0x607A, 0x00);
    public static readonly OdAddress ProfileVelocity = new(0x6081, 0x00);
    public static readonly OdAddress ProfileAcceleration = new(0x6083, 0x00);
    public static readonly OdAddress ProfileDeceleration = new(0x6084, 0x00);
    public static readonly OdAddress TorqueSlope = new(0x6087, 0x00);
    public static readonly OdAddress HomingMethod = new(0x6098, 0x00);
    public static readonly OdAddress TargetVelocity = new(0x60FF, 0x00);

    // ── 厂商自定义对象 ──────────────────────────────────────
    public static class Vendor
    {
        public static readonly OdAddress SaveParameters = new(0x1010, 0x01);
        public static readonly OdAddress TorqueMaxSpeed = new(0x201A, 0x00);
        public static readonly OdAddress VelocityAcceleration = new(0x201C, 0x00);
        public static readonly OdAddress VelocityDeceleration = new(0x201D, 0x00);
        public static readonly OdAddress HomingParam2034 = new(0x2034, 0x00);
        public static readonly OdAddress FirmwareVersion = new(0x300B, 0x00);
    }

    // ── PDO 配置对象 ────────────────────────────────────────
    public static class Pdo
    {
        public static ushort TpdoCommBase(byte tpdoNumber) => (ushort)(0x1800 - 1 + tpdoNumber);
        public static ushort TpdoMappingBase(byte tpdoNumber) => (ushort)(0x1A00 - 1 + tpdoNumber);
        public static ushort RpdoCommBase(byte rpdoNumber) => (ushort)(0x1400 - 1 + rpdoNumber);
        public static ushort RpdoMappingBase(byte rpdoNumber) => (ushort)(0x1600 - 1 + rpdoNumber);
    }
}
