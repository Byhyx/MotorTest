using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace MotorTester.Wpf.Converters;

public class AlarmCodeToColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && s != "无"
            ? new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28))
            : new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
