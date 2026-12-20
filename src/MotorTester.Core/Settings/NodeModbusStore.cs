using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MotorTester.Core.Settings;

/// <summary>
/// 按节点管理 Modbus 外设参数的独立 YAML 文件存储。
/// 文件路径: modbus_node_{nodeId}.yaml
/// </summary>
public class NodeModbusStore
{
    private static readonly ISerializer _serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .Build();

    private static readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private readonly string _filePath;
    private readonly PeripheralSettings _fallback;

    public NodeModbusStore(byte nodeId, PeripheralSettings fallback)
    {
        _filePath = Path.Combine(AppContext.BaseDirectory, "persist", "nodes", $"modbus_node_{nodeId}.yaml");
        _fallback = fallback;
    }

    public NodeModbusSettings Load()
    {
        if (!File.Exists(_filePath))
        {
            // 首次加载：从全局配置迁移初始值
            var migrated = NodeModbusSettings.FromPeripheral(_fallback);
            SaveAtomic(migrated);
            return migrated;
        }

        try
        {
            var yaml = File.ReadAllText(_filePath);
            var settings = _deserializer.Deserialize<NodeModbusSettings>(yaml);
            return settings ?? new NodeModbusSettings();
        }
        catch
        {
            return new NodeModbusSettings();
        }
    }

    public void Save(NodeModbusSettings settings)
    {
        SaveAtomic(settings);
    }

    private void SaveAtomic(NodeModbusSettings settings)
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
