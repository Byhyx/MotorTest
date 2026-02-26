using System.Text.Json;
using System.Text.Json.Serialization;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 耐久测试配置文件（JSON 导入/导出），保存在 exe 同级目录
/// </summary>
public class TestConfigProfile
{
    public string ProfileName { get; set; } = "默认配置";
    public string CreatedAt   { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    // 模式
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TestMode Mode { get; set; } = TestMode.Velocity;

    // 速度模式
    public int VelocityRpm  { get; set; } = 100;
    public int ForwardMs    { get; set; } = 2000;
    public int ReverseMs    { get; set; } = 2000;
    public int VelStopMs    { get; set; } = 500;

    // 位置模式
    public int    PositionA       { get; set; } = 10000;
    public int    PositionB       { get; set; } = -10000;
    public int    PositionWindow  { get; set; } = 50;
    public int    ProfileVelocity { get; set; } = 500;
    public int    AccelMs         { get; set; } = 200;
    public int    DecelMs         { get; set; } = 200;

    // 力矩模式
    public short TargetTorque   { get; set; } = 500;
    public int   TorqueMaxSpeed { get; set; } = 1000;
    public int   TorqueRampMs   { get; set; } = 200;

    // 公共
    public int StopTimeS  { get; set; } = 3;
    public int LoopCount  { get; set; } = 0;

    // 阈值
    public double CurrentThreshold     { get; set; } = 10.0;
    public double TorqueThreshold      { get; set; } = 80.0;
    public double TemperatureThreshold { get; set; } = 70.0;
    public double VoltageMinThreshold  { get; set; } = 20.0;
    public double VoltageMaxThreshold  { get; set; } = 60.0;

    // 采集
    public int CollectionTimeS { get; set; } = 60;

    // ── 序列化选项 ──────────────────────────────────────────
    private static readonly JsonSerializerOptions _opts = new()
    {
        WriteIndented = true,
        Converters    = { new JsonStringEnumConverter() }
    };

    public static TestConfigProfile FromJson(string json)
        => JsonSerializer.Deserialize<TestConfigProfile>(json, _opts)
           ?? new TestConfigProfile();

    public string ToJson()
        => JsonSerializer.Serialize(this, _opts);

    /// <summary>保存到指定路径（原子写入）</summary>
    public void SaveTo(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson(), System.Text.Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>从指定路径加载，文件不存在返回 null</summary>
    public static TestConfigProfile? LoadFrom(string path)
    {
        if (!File.Exists(path)) return null;
        return FromJson(File.ReadAllText(path, System.Text.Encoding.UTF8));
    }
}
