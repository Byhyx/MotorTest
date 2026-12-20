using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Core.Settings;

/// <summary>
/// 按节点管理耐久测试参数的独立 YAML 文件存储。
/// 文件路径: persist/nodes/test_sequence_node_{nodeId}.yaml
/// </summary>
public class NodeTestSequenceStore
{
    private static readonly ISerializer _serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly string _filePath;

    public NodeTestSequenceStore(byte nodeId)
    {
        _filePath = Path.Combine(AppContext.BaseDirectory, "persist", "nodes", $"test_sequence_node_{nodeId}.yaml");
    }

    public TestSequenceSettings Load()
    {
        if (!File.Exists(_filePath))
            return new TestSequenceSettings();

        try
        {
            var yaml = File.ReadAllText(_filePath);
            return _deserializer.Deserialize<TestSequenceSettings>(yaml) ?? new TestSequenceSettings();
        }
        catch
        {
            return new TestSequenceSettings();
        }
    }

    public void Save(TestSequenceSettings settings)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = _filePath + ".tmp";
        var yaml = _serializer.Serialize(settings);
        File.WriteAllText(tmp, yaml);
        File.Move(tmp, _filePath, overwrite: true);
    }
}
