using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace MotorTester.Wpf.Converters;

public class DropCountToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is long count && count > 0)
            return Brushes.OrangeRed;
        return Brushes.Black;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
