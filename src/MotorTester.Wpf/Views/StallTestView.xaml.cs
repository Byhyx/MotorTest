using System.Windows.Controls;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class StallTestView : UserControl
{
    public StallTestView()
    {
        InitializeComponent();
    }

    private StallTestViewModel? Vm => DataContext as StallTestViewModel;

    private void RunLogBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox box)
            return;

        if (Vm?.AutoScrollLog == true)
            box.ScrollToEnd();
    }
}
