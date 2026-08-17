namespace MotorTester.Wpf.Concurrency;

public sealed class NodeExecutionPolicy : INodeExecutionPolicy
{
    public int MaxReadsPerNode  => 1;
    /// <summary>
    /// 允许多个写锁共存（如测试 + 参数写入），底层 SdoClient 按 SemaphoreSlim(1,1) 串行，
    /// 这里只做逻辑层面的占用提示，不再硬性阻塞。
    /// </summary>
    public int MaxWritesPerNode => 3;
}
