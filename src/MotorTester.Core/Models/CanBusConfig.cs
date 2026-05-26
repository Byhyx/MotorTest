namespace MotorTester.Core.Models;

public enum BaudRate
{
    Baud125K,
    Baud250K,
    Baud500K,
    Baud1000K
}

public class CanBusConfig
{
    public uint DeviceIndex { get; set; } = 0;
    public uint Channel { get; set; } = 0;
    public BaudRate BaudRate { get; set; } = BaudRate.Baud500K;
    public bool ListenOnly { get; set; } = false;
}
