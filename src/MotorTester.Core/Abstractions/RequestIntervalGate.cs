namespace MotorTester.Core.Abstractions;

/// <summary>
/// Serializes requests and enforces a minimum interval between two request starts.
/// </summary>
public sealed class RequestIntervalGate
{
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly TimeSpan _minInterval;
    private DateTime _lastRequestStartedUtc = DateTime.MinValue;

    public RequestIntervalGate(TimeSpan minInterval)
    {
        if (minInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(minInterval));

        _minInterval = minInterval;
    }

    public async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken ct = default)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        await _queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DelayIfRequiredAsync(ct).ConfigureAwait(false);
            await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _queue.Release();
        }
    }

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        await _queue.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DelayIfRequiredAsync(ct).ConfigureAwait(false);
            return await action(ct).ConfigureAwait(false);
        }
        finally
        {
            _queue.Release();
        }
    }

    private async Task DelayIfRequiredAsync(CancellationToken ct)
    {
        var elapsed = DateTime.UtcNow - _lastRequestStartedUtc;
        var wait = _minInterval - elapsed;
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, ct).ConfigureAwait(false);

        _lastRequestStartedUtc = DateTime.UtcNow;
    }
}
