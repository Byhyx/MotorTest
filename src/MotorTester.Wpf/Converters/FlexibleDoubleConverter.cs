using System.Globalization;
using System.Windows.Data;

namespace MotorTester.Wpf.Converters;

[ValueConversion(typeof(double), typeof(string))]
public sealed class FlexibleDoubleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double number)
            return string.Empty;

        return number.ToString("0.###", CultureInfo.CurrentCulture);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string text)
            return Binding.DoNothing;

        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return Binding.DoNothing;

        var normalized = NormalizeNumericText(trimmed);
        if (IsIncompleteNumber(normalized))
            return Binding.DoNothing;

        if (TryParse(normalized, out var parsed))
            return parsed;

        return Binding.DoNothing;
    }

    private static bool TryParse(string text, out double value)
    {
        const NumberStyles style = NumberStyles.Float;

        return double.TryParse(text, style, CultureInfo.CurrentCulture, out value)
               || double.TryParse(text, style, CultureInfo.InvariantCulture, out value)
               || double.TryParse(text.Replace(',', '.'), style, CultureInfo.InvariantCulture, out value)
               || double.TryParse(text.Replace('.', ','), style, CultureInfo.CurrentCulture, out value);
    }

    private static string NormalizeNumericText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c >= '\uFF10' && c <= '\uFF19')
            {
                chars[i] = (char)(c - '\uFF10' + '0');
                continue;
            }

            if (c is '\u3002' or '\uFF0E')
            {
                chars[i] = '.';
                continue;
            }

            if (c == '\uFF0C')
                chars[i] = ',';
        }

        return new string(chars);
    }

    private static bool IsIncompleteNumber(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        if (text is "+" or "-" or "." or "," or "+." or "-." or "+," or "-,")
            return true;

        return text.EndsWith('.') || text.EndsWith(',');
    }
}
