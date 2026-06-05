using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;
using MotorTester.Infrastructure.CanOpen;

namespace MotorTester.Infrastructure;

public sealed class MotorControllerFactory : IMotorControllerFactory
{
    private readonly ISdoClient _sdo;
    private readonly ICanOpenRouter _router;
    private readonly INmtService _nmt;
    private readonly ISettingsService _settings;

    public MotorControllerFactory(ISdoClient sdo, ICanOpenRouter router, INmtService nmt, ISettingsService settings)
    {
        _sdo    = sdo;
        _router = router;
        _nmt    = nmt;
        _settings = settings;
    }

    public IMotorController Create(byte nodeId)
        => new MotorController(nodeId, _sdo, _router, _nmt, _settings.Current.TpdoMapping);
}
