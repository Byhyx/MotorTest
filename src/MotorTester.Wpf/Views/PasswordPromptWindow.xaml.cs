using System.Windows;
using System.Windows.Input;

namespace MotorTester.Wpf.Views;

public partial class PasswordPromptWindow : Window
{
    public string Prompt { get; }
    public string PasswordText => PwdBox.Password;

    public PasswordPromptWindow(string prompt)
    {
        Prompt = prompt;
        InitializeComponent();
        DataContext = this;
        Loaded += (_, _) =>
        {
            PwdBox.Focus();
            Keyboard.Focus(PwdBox);
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void PwdBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
    }
}
