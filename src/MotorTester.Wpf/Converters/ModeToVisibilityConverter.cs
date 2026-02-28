using System.Globalization;
using System.Windows;
using System.Windows.Data;
namespace MotorTester.Wpf.Converters;

/// <summary>
/// 用法：Converter={StaticResource ModeVisConverter}, ConverterParameter=EnumMemberName
/// 当枚举值的名称 == ConverterParameter 时返回 Visible，否则 Collapsed。
/// ConvertBack：当 value 为 true 时返回对应枚举值（供 RadioButton TwoWay 绑定）。
/// </summary>
public sealed class ModeToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is not string name) return Visibility.Collapsed;
        bool match = string.Equals(value.ToString(), name, StringComparison.Ordinal);
        if (targetType == typeof(bool) || targetType == typeof(bool?)) return match;
        return match ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter is string name && targetType.IsEnum)
            return Enum.Parse(targetType, name);
        return Binding.DoNothing;
    }
}
