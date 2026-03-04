using System.Windows;
using System.Windows.Threading;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf;

public class WpfDispatcher : IUiDispatcher
{
    public void Invoke(Action action)
    {
        if (Application.Current?.Dispatcher != null)
            Application.Current.Dispatcher.Invoke(action);
    }

    public Task InvokeAsync(Action action)
    {
        if (Application.Current?.Dispatcher != null)
            return Application.Current.Dispatcher.InvokeAsync(action, DispatcherPriority.Render).Task;
        return Task.CompletedTask;
    }
}
