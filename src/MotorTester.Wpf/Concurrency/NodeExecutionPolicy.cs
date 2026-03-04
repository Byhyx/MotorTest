namespace MotorTester.Wpf.Concurrency;

public sealed class NodeExecutionPolicy : INodeExecutionPolicy
{
    public int MaxReadsPerNode  => 1;
    public int MaxWritesPerNode => 1;
}
