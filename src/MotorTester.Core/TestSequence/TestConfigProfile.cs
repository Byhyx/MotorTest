using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Core.TestSequence;

/// <summary>
/// 耐久测试配置文件（YAML 导入/导出）。
/// 继承 TestConfig，额外携带元数据和序列化方法。
/// </summary>
public class TestConfigProfile : TestConfig
{
    public string ProfileName { get; set; } = "默认配置";
    public string CreatedAt   { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    private static readonly ISerializer _serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static TestConfigProfile FromYaml(string yaml)
        => _deserializer.Deserialize<TestConfigProfile>(yaml)
           ?? new TestConfigProfile();

    public string ToYaml()
        => _serializer.Serialize(this);

    /// <summary>保存到指定路径（原子写入）</summary>
    public void SaveTo(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToYaml(), System.Text.Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>从指定路径加载，文件不存在返回 null</summary>
    public static TestConfigProfile? LoadFrom(string path)
    {
        if (!File.Exists(path)) return null;
        return FromYaml(File.ReadAllText(path, System.Text.Encoding.UTF8));
    }
}
