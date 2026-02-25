namespace MotorTester.Core.Settings;

public class TpdoMappingEntry
{
    public string ObjectIndex { get; set; } = "0x3000";
    public string SubIndex { get; set; } = "0x00";
    public int BitLength { get; set; } = 16;
}

public class TpdoChannelConfig
{
    public string TxPdoIndex { get; set; } = "0x1800";
    public string CobIdOffset { get; set; } = "0x180";
    public int TransmissionType { get; set; } = 255;
    public int EventTimerMs { get; set; } = 50;
    public int InhibitTime { get; set; } = 0;
    public int SyncStartValue { get; set; } = 0;
    public List<TpdoMappingEntry> Mappings { get; set; } = new();
}

public class TpdoMappingConfig
{
    public List<TpdoChannelConfig> PdoChannels { get; set; } = new();
}
