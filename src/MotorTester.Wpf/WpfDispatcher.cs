using System.Windows;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf;

public class WpfDispatcher : IUiDispatcher
{
    public void Invoke(Action action) =>
        Application.Current.Dispatcher.Invoke(action);
}
