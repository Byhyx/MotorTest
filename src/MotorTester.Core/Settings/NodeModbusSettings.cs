namespace MotorTester.Core.Settings;

/// <summary>
/// 每个节点的 Modbus 外设配置，持久化到 modbus_node_{nodeId}.yaml
/// </summary>
public class NodeModbusSettings
{
    // ── 外设启用 ───────────────────────────────────────────
    public bool ModbusEnabled { get; set; }
    public bool DynamometerEnabled { get; set; }
    public bool SensorEnabled { get; set; }
    public bool RelayEnabled { get; set; }

    // ── 从站 ID / 寄存器 ──────────────────────────────────
    public byte DynamometerSlaveId { get; set; } = 2;
    public byte SensorSlaveId { get; set; } = 1;
    public ushort DynamometerTorqueRegister { get; set; } = 0x1E00;
    public ushort SensorStartRegister { get; set; }
    public ushort SensorRegisterCount { get; set; } = 6;

    // ── 继电器 ────────────────────────────────────────────
    public byte RelaySlaveId { get; set; } = 1;
    public ushort RelayStartRegister { get; set; }
    public ushort RelayQuantity { get; set; } = 1;
    public ushort RelayOffValue { get; set; }
    public ushort RelayOnValue { get; set; }
    public int RelayOffDelayMs { get; set; } = 5000;

    // ── 测功机标定 ────────────────────────────────────────
    public int DynamometerMaxStep { get; set; } = 255;
    public double DynamometerRangeMaxNm { get; set; } = 50;
    public int CalibrationSettleDelayMs { get; set; } = 200;
    public double DynamometerTargetTorqueNm { get; set; }
    public string DynamometerRangeTablePath { get; set; } = string.Empty;

    // ── 负载序列 ──────────────────────────────────────────
    public string LoadSequencePath { get; set; } = string.Empty;

    /// <summary>从全局 PeripheralSettings 迁移初始值</summary>
    public static NodeModbusSettings FromPeripheral(PeripheralSettings p)
    {
        return new NodeModbusSettings
        {
            ModbusEnabled = p.ModbusEnabled,
            DynamometerEnabled = p.DynamometerEnabled,
            SensorEnabled = p.SensorEnabled,
            RelayEnabled = p.RelayModule.Enabled,
            DynamometerSlaveId = p.DynamometerSlaveId,
            SensorSlaveId = p.SensorSlaveId,
            DynamometerTorqueRegister = p.DynamometerTorqueRegister,
            SensorStartRegister = p.SensorStartRegister,
            SensorRegisterCount = p.SensorRegisterCount,
            RelaySlaveId = p.RelayModule.SlaveId,
            RelayStartRegister = p.RelayModule.StartRegister,
            RelayQuantity = p.RelayModule.Quantity,
            RelayOffValue = p.RelayModule.OffValue,
            RelayOnValue = p.RelayModule.OnValue,
            RelayOffDelayMs = p.RelayModule.OffDelayMs,
            DynamometerMaxStep = p.Dynamometer.MaxStep,
            DynamometerRangeMaxNm = p.Dynamometer.RangeMaxNm,
            CalibrationSettleDelayMs = p.Dynamometer.CalibrationSettleDelayMs,
            DynamometerTargetTorqueNm = p.Dynamometer.TargetTorqueNm,
            DynamometerRangeTablePath = p.Dynamometer.RangeTablePath,
        };
    }
}
