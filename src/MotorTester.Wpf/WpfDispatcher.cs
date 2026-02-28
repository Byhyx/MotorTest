using System.Windows;
using System.Windows.Threading;
using MotorTester.Core.Abstractions;

namespace MotorTester.Wpf;

public class WpfDispatcher : IUiDispatcher
{
    public void Invoke(Action action) =>
        Application.Current.Dispatcher.Invoke(action);

    public Task InvokeAsync(Action action) =>
        Application.Current.Dispatcher.InvokeAsync(action, DispatcherPriority.Render).Task;
}
