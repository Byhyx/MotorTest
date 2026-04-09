using System.Globalization;

namespace MotorTester.Core.Peripherals;

/// <summary>
/// Dynamometer lookup table (0~255 step mapped to actual torque).
/// </summary>
public sealed class DynamometerTorqueTable
{
    private readonly List<DynamometerTorquePoint> _points;

    public double RangeMaxNm { get; }
    public IReadOnlyList<DynamometerTorquePoint> Points => _points;

    public DynamometerTorqueTable(double rangeMaxNm, IEnumerable<DynamometerTorquePoint> points)
    {
        if (rangeMaxNm <= 0)
            throw new ArgumentOutOfRangeException(nameof(rangeMaxNm), "Range max must be greater than 0.");

        RangeMaxNm = rangeMaxNm;
        _points = points
            .GroupBy(p => p.Step)
            .Select(g => g.Last())
            .OrderBy(p => p.Step)
            .ToList();

        if (_points.Count == 0)
            throw new InvalidDataException("Torque table requires at least one valid point.");
    }

    public bool TryMapTargetTorque(double targetTorqueNm, out byte step, out double mappedTorqueNm)
    {
        step = 0;
        mappedTorqueNm = 0;

        if (_points.Count == 0 || double.IsNaN(targetTorqueNm) || double.IsInfinity(targetTorqueNm))
            return false;

        var (minTorqueNm, maxTorqueNm) = GetTorqueRange();
        var (lowerToleranceNm, upperToleranceNm) = GetBoundaryTolerance();
        if (targetTorqueNm < minTorqueNm - lowerToleranceNm || targetTorqueNm > maxTorqueNm + upperToleranceNm)
            return false;

        var nearest = _points
            .OrderBy(p => Math.Abs(p.TorqueNm - targetTorqueNm))
            .ThenBy(p => p.Step)
            .First();

        step = nearest.Step;
        mappedTorqueNm = nearest.TorqueNm;
        return true;
    }

    private (double LowerToleranceNm, double UpperToleranceNm) GetBoundaryTolerance()
    {
        if (_points.Count < 2)
            return (0, 0);

        var firstSpan = Math.Abs(_points[1].TorqueNm - _points[0].TorqueNm);
        var lastSpan = Math.Abs(_points[^1].TorqueNm - _points[^2].TorqueNm);
        return (firstSpan / 2.0, lastSpan / 2.0);
    }

    public (double MinTorqueNm, double MaxTorqueNm) GetTorqueRange()
    {
        var min = _points.Min(p => p.TorqueNm);
        var max = _points.Max(p => p.TorqueNm);
        return (min, max);
    }

    public IEnumerable<(byte Step, double TorqueNm, double? ResolutionNm)> EnumerateWithResolution()
    {
        for (int i = 0; i < _points.Count; i++)
        {
            var current = _points[i];
            double? resolution = null;
            if (i < _points.Count - 1)
                resolution = _points[i + 1].TorqueNm - current.TorqueNm;

            yield return (current.Step, current.TorqueNm, resolution);
        }
    }

    public string GetRangeLabel()
    {
        string value = Math.Abs(RangeMaxNm - Math.Round(RangeMaxNm)) < 1e-9
            ? RangeMaxNm.ToString("0", CultureInfo.InvariantCulture)
            : RangeMaxNm.ToString("0.###", CultureInfo.InvariantCulture);
        return $"0~{value}";
    }
}
