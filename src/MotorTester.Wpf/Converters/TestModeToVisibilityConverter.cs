using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MotorTester.Core.TestSequence;

namespace MotorTester.Wpf.Converters;

/// <summary>
/// 用法：Converter={StaticResource TestModeVisConverter}, ConverterParameter=Velocity
/// 当 SelectedMode == ConverterParameter 时返回 Visible，否则 Collapsed
/// </summary>
[ValueConversion(typeof(TestMode), typeof(Visibility))]
public sealed class TestModeToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is TestMode mode && parameter is string name
            && Enum.TryParse<TestMode>(name, out var target))
            return mode == target ? Visibility.Visible : Visibility.Collapsed;
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
