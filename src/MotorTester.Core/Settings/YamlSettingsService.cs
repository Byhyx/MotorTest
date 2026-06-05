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

    public AppSettings Current { get; private set; } = new();

    public YamlSettingsService(string settingsPath = "appsettings.yaml")
    {
        _settingsPath = settingsPath;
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

}
