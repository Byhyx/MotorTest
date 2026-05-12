using System.Windows;
using System.Windows.Controls;
using MotorTester.Wpf.ViewModels;

namespace MotorTester.Wpf.Views;

public partial class FilterConfigWindow : Window
{
    private readonly FilterConfigViewModel _vm;

    public FilterConfigWindow(FilterConfigViewModel viewModel)
    {
        _vm = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.ConfirmRequested += OnConfirm;
        viewModel.CancelRequested += OnCancel;
        viewModel.PropertyChanged += OnVmPropertyChanged;
        EndIdTextBox.IsEnabled = viewModel.IsRangeMode;
    }

    private void OnConfirm()
    {
        DialogResult = true;
        Close();
    }

    private void OnCancel()
    {
        DialogResult = false;
        Close();
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox combo && combo.SelectedIndex >= 0)
            _vm.CurrentMode = (FilterMode)combo.SelectedIndex;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterConfigViewModel.IsRangeMode))
            EndIdTextBox.IsEnabled = _vm.IsRangeMode;
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.ConfirmRequested -= OnConfirm;
        _vm.CancelRequested -= OnCancel;
        base.OnClosed(e);
    }
}
