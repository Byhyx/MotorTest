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

    public AppSettings Current { get; private set; } = new();

    public JsonSettingsService(string settingsPath = "appsettings.json")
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

}
