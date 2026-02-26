namespace MotorTester.Core.Mileage;

/// <summary>里程持久化（kilometer.csv）</summary>
public sealed class MileageRepository
{
    private readonly string _filePath;

    public MileageRepository(string filePath) => _filePath = filePath;

    /// <summary>加载所有节点里程，key=nodeId</summary>
    public Dictionary<byte, double> Load()
    {
        var result = new Dictionary<byte, double>();
        if (!File.Exists(_filePath)) return result;

        foreach (var line in File.ReadAllLines(_filePath))
        {
            if (line.StartsWith("NodeId")) continue; // 跳过表头
            var parts = line.Split(',');
            if (parts.Length < 2) continue;
            if (byte.TryParse(parts[0].Trim(), out byte id) &&
                double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double km))
                result[id] = km;
        }
        return result;
    }

    /// <summary>原子保存所有节点里程</summary>
    public void Save(IReadOnlyDictionary<byte, double> data)
    {
        var tmp = _filePath + ".tmp";
        using (var w = new StreamWriter(tmp, false, System.Text.Encoding.UTF8))
        {
            w.WriteLine("NodeId,Kilometers,LastUpdated");
            foreach (var (id, km) in data)
                w.WriteLine($"{id},{km:F6},{DateTime.Now:O}");
        }
        File.Move(tmp, _filePath, overwrite: true);
    }
}
