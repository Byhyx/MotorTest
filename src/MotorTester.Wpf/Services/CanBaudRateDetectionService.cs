using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.Services;

public sealed record CanBaudRateDetectionResult(
    BaudRate BaudRate,
    int TotalFrames,
    int HeartbeatFrames,
    int CanOpenFrames,
    int ProbeResponseFrames,
    double Score,
    bool IsSuccessful,
    string Message);

public sealed class CanBaudRateDetectionService
{
    private static readonly BaudRate[] CandidateBaudRates =
    [
        BaudRate.Baud125K,
        BaudRate.Baud250K,
        BaudRate.Baud500K,
        BaudRate.Baud1000K
    ];

    private readonly ICanBus _canBus;
    private readonly ILogger<CanBaudRateDetectionService> _logger;

    public CanBaudRateDetectionService(ICanBus canBus, ILogger<CanBaudRateDetectionService> logger)
    {
        _canBus = canBus;
        _logger = logger;
    }

    public async Task<IReadOnlyList<CanBaudRateDetectionResult>> DetectAsync(
        uint deviceIndex,
        uint channel,
        int listenWindowMs,
        bool enableActiveProbe,
        CancellationToken cancellationToken = default)
    {
        if (listenWindowMs < 200 || listenWindowMs > 10000)
            throw new ArgumentOutOfRangeException(nameof(listenWindowMs), "侦测时长范围为 200~10000ms。");

        var results = new List<CanBaudRateDetectionResult>(CandidateBaudRates.Length);

        foreach (var baudRate in CandidateBaudRates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _canBus.Close();

            var totalFrames = 0;
            var heartbeatFrames = 0;
            var canOpenFrames = 0;
            var probeResponseFrames = 0;

            void OnFrameReceived(CanFrame frame)
            {
                Interlocked.Increment(ref totalFrames);
                if (frame.Id is >= 0x700 and <= 0x77F)
                    Interlocked.Increment(ref heartbeatFrames);
                if (frame.Id <= 0x77F)
                    Interlocked.Increment(ref canOpenFrames);
                if (frame.Id is >= 0x580 and <= 0x5FF)
                    Interlocked.Increment(ref probeResponseFrames);
            }

            try
            {
                await _canBus.OpenAsync(new CanBusConfig
                {
                    DeviceIndex = deviceIndex,
                    Channel = channel,
                    BaudRate = baudRate,
                    ListenOnly = true // 侦听时使用只读模式，不参与总线通信
                });

                _canBus.FrameReceived += OnFrameReceived;

                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var probeTask = enableActiveProbe
                    ? RunActiveProbeAsync(probeCts.Token)
                    : Task.CompletedTask;

                await Task.Delay(listenWindowMs, cancellationToken);
                probeCts.Cancel();

                try
                {
                    await probeTask;
                }
                catch (OperationCanceledException) when (probeCts.IsCancellationRequested)
                {
                }

                var score = CalculateScore(totalFrames, heartbeatFrames, canOpenFrames, probeResponseFrames);
                results.Add(new CanBaudRateDetectionResult(
                    baudRate,
                    totalFrames,
                    heartbeatFrames,
                    canOpenFrames,
                    probeResponseFrames,
                    score,
                    true,
                    "OK"));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CAN波特率侦测失败: BaudRate={BaudRate}", baudRate);
                results.Add(new CanBaudRateDetectionResult(
                    baudRate,
                    totalFrames,
                    heartbeatFrames,
                    canOpenFrames,
                    probeResponseFrames,
                    0,
                    false,
                    ex.Message));
            }
            finally
            {
                _canBus.FrameReceived -= OnFrameReceived;
                _canBus.Close();
            }
        }

        return results;
    }

    private async Task RunActiveProbeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            for (byte nodeId = 1; nodeId <= 16; nodeId++)
            {
                // 只读探测: 读取对象 0x1000:00 (Device Type)，尽量降低对设备状态的影响。
                _canBus.Send(new CanFrame(0x600u + nodeId, [0x40, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00]));
            }

            await Task.Delay(120, cancellationToken);
        }
    }

    private static double CalculateScore(
        int totalFrames,
        int heartbeatFrames,
        int canOpenFrames,
        int probeResponseFrames)
    {
        if (totalFrames == 0 && heartbeatFrames == 0 && canOpenFrames == 0 && probeResponseFrames == 0)
            return 0;

        return
            (heartbeatFrames * 100d) +
            (probeResponseFrames * 80d) +
            (canOpenFrames * 5d) +
            totalFrames;
    }
}
