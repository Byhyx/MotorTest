namespace MotorTester.Wpf.Concurrency;

public interface INodeExecutionPolicy
{
    int MaxReadsPerNode  { get; }
    int MaxWritesPerNode { get; }
}
