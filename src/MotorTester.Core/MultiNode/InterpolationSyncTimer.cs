using System.Diagnostics;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.MultiNode;

public sealed class InterpolationSyncTimer : IDisposable
{
    private readonly ICanBus _canBus;
    private Thread? _thread;
    private volatile bool _running;
    private int _periodMs;

    public InterpolationSyncTimer(ICanBus canBus)
    {
        _canBus = canBus;
    }

    public void Start(int periodMs)
    {
        if (_running) return;
        _periodMs = periodMs;
        _running = true;
        _thread = new Thread(TimerLoop) { Priority = ThreadPriority.Highest, IsBackground = true };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(1000);
    }

    private void TimerLoop()
    {
        var sw = Stopwatch.StartNew();
        long nextTick = _periodMs;

        while (_running)
        {
            var elapsed = sw.ElapsedMilliseconds;
            if (elapsed >= nextTick)
            {
                _canBus.Send(new CanFrame { Id = 0x80, Data = Array.Empty<byte>() });
                nextTick += _periodMs;
            }
            else
            {
                var wait = (int)(nextTick - elapsed);
                if (wait > 2) Thread.Sleep(wait - 1);
                else Thread.SpinWait(100);
            }
        }
    }

    public void Dispose() => Stop();
}
