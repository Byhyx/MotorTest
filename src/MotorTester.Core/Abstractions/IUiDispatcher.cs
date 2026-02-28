namespace MotorTester.Core.Abstractions;

/// <summary>
/// UI 线程调度抽象，ViewModel 通过此接口切换到 UI 线程，不直接依赖 WPF。
/// 测试时注入 SyncDispatcher（同步直接执行），生产时注入 WpfDispatcher。
/// </summary>
public interface IUiDispatcher
{
    void Invoke(Action action);
    Task InvokeAsync(Action action);
}
