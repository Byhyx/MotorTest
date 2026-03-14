using System.Windows;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel vm, INodeManager nodeManager)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
