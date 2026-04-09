namespace MotorTester.Core.Peripherals;

public class RelayModuleConfig
{
    public byte SlaveId { get; set; } = 1;
    public ushort StartRegister { get; set; } = 0;
    public ushort Quantity { get; set; } = 1;
    public ushort OffValue { get; set; } = 0;
    public ushort OnValue { get; set; } = 1;
    public int OffDelayMs { get; set; } = 5000;

    public RelayModuleConfig Normalize()
    {
        return new RelayModuleConfig
        {
            SlaveId = SlaveId == 0 ? (byte)1 : SlaveId,
            StartRegister = StartRegister,
            Quantity = Quantity == 0 ? (ushort)1 : Quantity,
            OffValue = OffValue,
            OnValue = OnValue,
            OffDelayMs = Math.Max(0, OffDelayMs)
        };
    }
}
