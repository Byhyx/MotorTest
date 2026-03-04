using System.Windows;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel vm, INodeManager nodeManager)
    {
        InitializeComponent();
        DataContext = vm;
        nodeManager.NodeTimeout += nodeId =>
            Dispatcher.Invoke(() =>
                MessageBox.Show(
                    $"节点 0x{nodeId:X2} 心跳超时，设备可能已离线。",
                    "节点离线",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning));
    }
}
