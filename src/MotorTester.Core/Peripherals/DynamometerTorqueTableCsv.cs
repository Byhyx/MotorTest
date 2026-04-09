using System.Globalization;
using System.Text;

namespace MotorTester.Core.Peripherals;

public static class DynamometerTorqueTableCsv
{
    public static void Save(string path, DynamometerTorqueTable table)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        using var writer = new StreamWriter(path, false, Encoding.UTF8);
        writer.WriteLine($"# RangeMaxNm={table.RangeMaxNm.ToString("0.###", CultureInfo.InvariantCulture)}");
        writer.WriteLine($"# GeneratedAt={DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        writer.WriteLine("Step,TorqueNm,ResolutionNm");
        foreach (var row in table.EnumerateWithResolution())
        {
            string torque = row.TorqueNm.ToString("0.######", CultureInfo.InvariantCulture);
            string resolution = row.ResolutionNm?.ToString("0.######", CultureInfo.InvariantCulture) ?? "";
            writer.WriteLine($"{row.Step},{torque},{resolution}");
        }
    }

    public static DynamometerTorqueTable Load(string path, double? fallbackRangeMaxNm = null)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Torque table file not found.", path);

        double? rangeFromMeta = null;
        var points = new List<DynamometerTorquePoint>();
        var lines = File.ReadAllLines(path, Encoding.UTF8);

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (line.StartsWith('#'))
            {
                if (line.StartsWith("# RangeMaxNm=", StringComparison.OrdinalIgnoreCase))
                {
                    var rangeText = line["# RangeMaxNm=".Length..].Trim();
                    if (double.TryParse(rangeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                        rangeFromMeta = parsed;
                }
                continue;
            }

            if (line.StartsWith("Step", StringComparison.OrdinalIgnoreCase))
                continue;

            var parts = line.Split(',', StringSplitOptions.None);
            if (parts.Length < 2)
                continue;

            if (!byte.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step))
                continue;
            if (!double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var torque))
                continue;

            points.Add(new DynamometerTorquePoint(step, torque));
        }

        if (points.Count == 0)
            throw new InvalidDataException("No valid points found in torque table file.");

        var rangeMaxNm = rangeFromMeta
            ?? fallbackRangeMaxNm
            ?? points.Max(p => p.TorqueNm);

        if (rangeMaxNm <= 0)
            throw new InvalidDataException("Invalid range max in torque table file.");

        return new DynamometerTorqueTable(rangeMaxNm, points);
    }

    public static string BuildDefaultFileName(double rangeMaxNm)
    {
        string maxText = Math.Abs(rangeMaxNm - Math.Round(rangeMaxNm)) < 1e-9
            ? rangeMaxNm.ToString("0", CultureInfo.InvariantCulture)
            : rangeMaxNm.ToString("0.###", CultureInfo.InvariantCulture);
        return $"0~{maxText}\u91CF\u7A0B\u8868.csv";
    }
}
