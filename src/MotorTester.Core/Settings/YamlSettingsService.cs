using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Core.Settings;

public class YamlSettingsService : ISettingsService
{
    private static readonly ISerializer _serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly string _settingsPath;
    private readonly string _tpdoMappingPath;

    public AppSettings Current { get; private set; } = new();

    public YamlSettingsService(string settingsPath = "appsettings.yaml", string tpdoMappingPath = "tpdo-mapping.yaml")
    {
        _settingsPath = settingsPath;
        _tpdoMappingPath = tpdoMappingPath;
        Load();
    }

    private void Load()
    {
        if (!File.Exists(_settingsPath))
        {
            Current = new AppSettings();
            SaveAsync().GetAwaiter().GetResult();
            return;
        }
        try
        {
            var yaml = File.ReadAllText(_settingsPath);
            Current = _deserializer.Deserialize<AppSettings>(yaml) ?? new AppSettings();
        }
        catch
        {
            Current = new AppSettings();
        }
    }

    public async Task SaveAsync()
    {
        var tmp = _settingsPath + ".tmp";
        var yaml = _serializer.Serialize(Current);
        await File.WriteAllTextAsync(tmp, yaml);
        File.Move(tmp, _settingsPath, overwrite: true);
    }

    public TpdoMappingConfig LoadTpdoMapping()
    {
        if (!File.Exists(_tpdoMappingPath))
            return CreateDefaultTpdoMapping();
        try
        {
            var yaml = File.ReadAllText(_tpdoMappingPath);
            return _deserializer.Deserialize<TpdoMappingConfig>(yaml) ?? CreateDefaultTpdoMapping();
        }
        catch
        {
            return CreateDefaultTpdoMapping();
        }
    }

    public async Task SaveTpdoMappingAsync(TpdoMappingConfig config)
    {
        var tmp = _tpdoMappingPath + ".tmp";
        var yaml = _serializer.Serialize(config);
        await File.WriteAllTextAsync(tmp, yaml);
        File.Move(tmp, _tpdoMappingPath, overwrite: true);
    }

    private static TpdoMappingConfig CreateDefaultTpdoMapping() => new()
    {
        PdoChannels =
        [
            new() { TxPdoIndex = "0x1800", CobIdOffset = "0x180", TransmissionType = 255, EventTimerMs = 50,
                Mappings = [
                    new() { ObjectIndex = "0x3000", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x3001", SubIndex = "0x00", BitLength = 32 },
                    new() { ObjectIndex = "0x3004", SubIndex = "0x00", BitLength = 16 }
                ]},
            new() { TxPdoIndex = "0x1801", CobIdOffset = "0x280", TransmissionType = 255, EventTimerMs = 50,
                Mappings = [
                    new() { ObjectIndex = "0x3005", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x3009", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300A", SubIndex = "0x00", BitLength = 32 }
                ]},
            new() { TxPdoIndex = "0x1802", CobIdOffset = "0x380", TransmissionType = 255, EventTimerMs = 50,
                Mappings = [
                    new() { ObjectIndex = "0x300D", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300E", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x300F", SubIndex = "0x00", BitLength = 32 }
                ]},
            new() { TxPdoIndex = "0x1803", CobIdOffset = "0x480", TransmissionType = 255, EventTimerMs = 50,
                Mappings = [
                    new() { ObjectIndex = "0x6041", SubIndex = "0x00", BitLength = 16 },
                    new() { ObjectIndex = "0x6061", SubIndex = "0x00", BitLength = 8  },
                    new() { ObjectIndex = "0x6064", SubIndex = "0x00", BitLength = 32 }
                ]}
        ]
    };
}
