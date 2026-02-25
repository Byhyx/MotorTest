namespace MotorTester.Core.Settings;

public interface ISettingsService
{
    AppSettings Current { get; }
    Task SaveAsync();
    TpdoMappingConfig LoadTpdoMapping();
    Task SaveTpdoMappingAsync(TpdoMappingConfig config);
}
