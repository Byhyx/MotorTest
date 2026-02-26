using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;

namespace MotorTester.Core.Mileage;

/// <summary>
/// 基于绝对位置脉冲累计里程（km）。
/// 方案B：每次 TPDO 更新取 int 差值，自然处理32位溢出。
/// </summary>
public sealed class MileageCalculator
{
    private readonly MileageSettings _settings;
    private int _lastPosition;
    private bool _initialized;
    private double _totalKm;

    public double TotalKm => _totalKm;

    public MileageCalculator(MileageSettings settings) => _settings = settings;

    /// <summary>喂入新的绝对位置，返回本次增量 km</summary>
    public double Feed(int absolutePosition)
    {
        if (!_initialized)
        {
            _lastPosition = absolutePosition;
            _initialized  = true;
            return 0;
        }

        // int 差值自然处理32位溢出（如 int.MaxValue → int.MinValue 差值为 1）
        int delta = absolutePosition - _lastPosition;
        _lastPosition = absolutePosition;

        double revs    = Math.Abs(delta) / (double)_settings.EncoderResolution;
        double meters  = revs / _settings.GearRatio * Math.PI * _settings.WheelDiameterM;
        double deltaKm = meters / 1000.0;
        _totalKm += deltaKm;
        return deltaKm;
    }

    public void Reset() { _totalKm = 0; _initialized = false; }

    public void SetTotal(double km) => _totalKm = km;
}
