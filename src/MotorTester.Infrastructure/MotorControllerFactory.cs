using MotorTester.Core.Abstractions;
using MotorTester.Infrastructure.CanOpen;

namespace MotorTester.Infrastructure;

public sealed class MotorControllerFactory : IMotorControllerFactory
{
    private readonly ISdoClient _sdo;
    private readonly ICanOpenRouter _router;
    private readonly INmtService _nmt;

    public MotorControllerFactory(ISdoClient sdo, ICanOpenRouter router, INmtService nmt)
    {
        _sdo    = sdo;
        _router = router;
        _nmt    = nmt;
    }

    public IMotorController Create(byte nodeId)
        => new MotorController(nodeId, _sdo, _router, _nmt);
}
