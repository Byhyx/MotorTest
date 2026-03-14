using System.Windows;
using System.Windows.Controls;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class PowerCycleView : UserControl
{
    public PowerCycleView()
    {
        InitializeComponent();
        Loaded   += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private PowerCycleViewModel? Vm => DataContext as PowerCycleViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.DiffAnalysisCompleted -= OnDiffAnalysisCompleted;
        Vm.DiffAnalysisCompleted += OnDiffAnalysisCompleted;
        Vm.ConfigurePositionsRequested -= OnConfigurePositionsRequested;
        Vm.ConfigurePositionsRequested += OnConfigurePositionsRequested;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (Vm is not null)
        {
            Vm.DiffAnalysisCompleted -= OnDiffAnalysisCompleted;
            Vm.ConfigurePositionsRequested -= OnConfigurePositionsRequested;
        }
    }

    private void OnDiffAnalysisCompleted(string result)
    {
        MessageBox.Show(result, "上下电差值统计", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnConfigurePositionsRequested()
    {
        if (Vm is null) return;
        var window = new PositionListWindow
        {
            Owner = Window.GetWindow(this),
            DataContext = new PositionListViewModel(Vm.PositionList)
        };
        window.ShowDialog();
    }
}
