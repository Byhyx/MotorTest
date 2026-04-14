using MotorTester.Core.Abstractions;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Tests.Parameters;

public class ParameterServiceTests
{
    private static readonly ParameterDefinition Int32Parameter = new()
    {
        Index = 0x6064,
        SubIndex = 0x00,
        Name = "UserPosition",
        DataType = ParameterDataType.Int32
    };

    [Fact]
    public async Task ReadAsync_ShouldReturnNull_WhenSdoResultFailed()
    {
        var sut = new ParameterService(new FakeSdoClient(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable)));

        var value = await sut.ReadAsync(0x01, Int32Parameter);

        Assert.Null(value);
    }

    [Fact]
    public async Task ReadAsync_ShouldReturnNull_WhenSdoDataMissing()
    {
        var sut = new ParameterService(new FakeSdoClient(SdoResult.Ok([])));

        var value = await sut.ReadAsync(0x01, Int32Parameter);

        Assert.Null(value);
    }

    [Fact]
    public async Task ReadAsync_ShouldDecodeInt32_WhenSdoReturnsFourBytes()
    {
        const int expected = 123456;
        var sut = new ParameterService(new FakeSdoClient(SdoResult.Ok(BitConverter.GetBytes(expected))));

        var value = await sut.ReadAsync(0x01, Int32Parameter);

        Assert.Equal(expected, value);
    }

    private sealed class FakeSdoClient : ISdoClient
    {
        private readonly SdoResult _readResult;

        public FakeSdoClient(SdoResult readResult)
        {
            _readResult = readResult;
        }

        public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, CancellationToken ct = default)
            => Task.FromResult(_readResult);

        public Task<SdoResult> ReadAsync(byte nodeId, OdAddress address, SdoRequestOptions options, CancellationToken ct = default)
            => Task.FromResult(_readResult);

        public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, CancellationToken ct = default)
            => Task.FromResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));

        public Task<SdoResult> WriteAsync(byte nodeId, OdAddress address, byte[] data, SdoRequestOptions options, CancellationToken ct = default)
            => Task.FromResult(SdoResult.Fail(SdoAbortCode.ResourceNotAvailable));
    }
}
