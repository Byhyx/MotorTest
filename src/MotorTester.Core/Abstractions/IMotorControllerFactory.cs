namespace MotorTester.Core.Abstractions;

public interface IMotorControllerFactory
{
    IMotorController Create(byte nodeId);
}
