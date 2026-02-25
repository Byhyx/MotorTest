using System.Globalization;
using System.Windows;
using System.Windows.Data;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.Converters;

/// <summary>
/// 用法：Converter={StaticResource ModeVisConverter}, ConverterParameter=ProfileVelocity
/// 当 SelectedModeKey == ConverterParameter 时返回 Visible，否则 Collapsed
/// </summary>
[ValueConversion(typeof(Cia402Mode), typeof(Visibility))]
public sealed class ModeToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Cia402Mode mode && parameter is string name
            && Enum.TryParse<Cia402Mode>(name, out var target))
            return mode == target ? Visibility.Visible : Visibility.Collapsed;
        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
