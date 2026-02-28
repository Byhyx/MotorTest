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
                MessageBox.Show($"节点 0x{nodeId:X2} 心跳超时，电机可能已断线。", "节点断线",
                    MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    private void CanOpenDiagView_Loaded(object sender, RoutedEventArgs e)
    {

    }
}
