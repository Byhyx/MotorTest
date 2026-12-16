namespace MotorTester.Core.Abstractions;

/// <summary>
/// CAN 流量优先级闸门：进入固件升级页面时暂停其他组件的 CAN 读写，退出后恢复。
/// </summary>
public interface ICanTrafficGate
{
    bool IsPaused { get; }

    /// <summary>进入固件升级高优先级模式，释放返回值后恢复正常流量。</summary>
    IDisposable PauseForFirmwareUpgrade();
}

public sealed class CanTrafficGate : ICanTrafficGate
{
    private int _pauseCount;

    public bool IsPaused => Volatile.Read(ref _pauseCount) > 0;

    public IDisposable PauseForFirmwareUpgrade()
    {
        Interlocked.Increment(ref _pauseCount);
        return new Scope(this);
    }

    private void Release() => Interlocked.Decrement(ref _pauseCount);

    private sealed class Scope : IDisposable
    {
        private CanTrafficGate? _owner;

        public Scope(CanTrafficGate owner) => _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Release();
        }
    }
}
