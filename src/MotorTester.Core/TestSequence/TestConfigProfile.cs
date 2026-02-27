using System.Text.Json;
using System.Text.Json.Serialization;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 耐久测试配置文件（JSON 导入/导出）。
/// 继承 TestConfig，额外携带元数据和序列化方法，避免字段重复定义。
/// </summary>
public class TestConfigProfile : TestConfig
{
    public string ProfileName { get; set; } = "默认配置";
    public string CreatedAt   { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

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
