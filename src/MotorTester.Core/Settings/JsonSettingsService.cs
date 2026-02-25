using System.Text.Json;

namespace MotorTester.Core.Settings;

public class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;
    private readonly string _tpdoMappingPath;

    public AppSettings Current { get; private set; } = new();

    public JsonSettingsService(string settingsPath = "appsettings.json", string tpdoMappingPath = "tpdo-mapping.json")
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
            var json = File.ReadAllText(_settingsPath);
            Current = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings();
        }
        catch
        {
            Current = new AppSettings();
        }
    }

    public async Task SaveAsync()
    {
        var tmp = _settingsPath + ".tmp";
        var json = JsonSerializer.Serialize(Current, _jsonOptions);
        await File.WriteAllTextAsync(tmp, json);
        File.Move(tmp, _settingsPath, overwrite: true);
    }

    public TpdoMappingConfig LoadTpdoMapping()
    {
        if (!File.Exists(_tpdoMappingPath))
            return CreateDefaultTpdoMapping();
        try
        {
            var json = File.ReadAllText(_tpdoMappingPath);
            return JsonSerializer.Deserialize<TpdoMappingConfig>(json, _jsonOptions) ?? CreateDefaultTpdoMapping();
        }
        catch
        {
            return CreateDefaultTpdoMapping();
        }
    }

    public async Task SaveTpdoMappingAsync(TpdoMappingConfig config)
    {
        var tmp = _tpdoMappingPath + ".tmp";
        var json = JsonSerializer.Serialize(config, _jsonOptions);
        await File.WriteAllTextAsync(tmp, json);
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
