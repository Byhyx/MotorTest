using System.Globalization;
using System.Windows.Data;

namespace MotorTester.Wpf.Converters;

public class NodeOnlineToHeaderConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length == 2 && values[0] is byte nodeId && values[1] is bool isOnline)
            return isOnline ? $"节点 0x{nodeId:X2}" : $"节点 0x{nodeId:X2} (离线)";
        return "节点";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
