using System.Windows;
using System.Windows.Controls;
using MotorTester.Core.TestSequence;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class TestSequenceView : UserControl
{
    public TestSequenceView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 初始化模式选择
        if (DataContext is TestSequenceViewModel vm)
        {
            ModeComboBox.SelectedIndex = vm.SelectedMode switch
            {
                TestMode.Velocity => 0,
                TestMode.Position => 1,
                TestMode.Torque => 2,
                _ => 0
            };
        }
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is TestSequenceViewModel vm && ModeComboBox.SelectedItem is ComboBoxItem item)
        {
            var tag = item.Tag?.ToString();
            vm.SelectedMode = tag switch
            {
                "Velocity" => TestMode.Velocity,
                "Position" => TestMode.Position,
                "Torque" => TestMode.Torque,
                _ => TestMode.Velocity
            };
        }
    }
}
