using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.TestSequence;


public enum TestSequenceState
{
    Idle,
    Running,
}

/// <summary>
/// 鑰愪箙娴嬭瘯搴忓垪寮曟搸
/// - 鏀寔閫熷害妯″紡锛堟鍙嶈浆寰幆锛夈€佷綅缃ā寮忥紙寰€澶嶈繍鍔級銆佸姏鐭╂ā寮?
/// - 闃堝€肩洃娴嬶細鐢垫祦銆佽浆鐭┿€佹俯搴﹁秴闄愭椂瑙﹀彂浜嬩欢
/// - 鏁版嵁閲囬泦锛氬湪鎸囧畾鏃堕棿鍐呰褰曡缁嗘暟鎹埌 CSV
/// </summary>
public sealed class TestSequenceEngine : IDisposable
{
    private readonly IMotorController _motor;
    private readonly IModbusClient?   _modbus;
    private readonly ITorqueTelemetryCache? _torqueTelemetryCache;
    private readonly ITorqueSensorReader? _torqueSensorReader;
    private readonly ProtocolTimings  _timings;
    private readonly TestDataRecorder _recorder = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;

    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private int _startFlag; // 0=绌洪棽, 1=杩愯涓?

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;
    private int? _currentVelocityCmd;
    private int? _currentPositionCmd;
    private int? _currentTorqueCmd;

    // Current load-step metadata (used by recorder).
    private int _currentLoadStep;
    private string _currentLoadDesc = "";
    // Latest Modbus polling values.
    private ushort[]? _latestModbusValues;
    // Latest torque-sensor telemetry values.
    private TorqueSensorReading? _latestSensorTelemetry;

    // Debounce alarm notifications: same type triggers at most once per 30s.
    private static readonly TimeSpan AlarmCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SensorTelemetryCacheMaxAge = TimeSpan.FromMilliseconds(600);
    private readonly Dictionary<string, DateTime> _lastAlarmTime = new();

    public TestSequenceState State { get; private set; } = TestSequenceState.Idle;
    public int CompletedLoops { get; private set; }
    public double PhaseElapsedS { get; private set; }
    public double PhaseTotalS { get; private set; }
    public double TotalElapsedS { get; private set; }
    public bool HasThresholdAlarm { get; private set; }
    public ThresholdAlarm? LastAlarm { get; private set; }

    /// <summary>鐘舵€?杩涘害鍙樺寲閫氱煡锛堝悗鍙扮嚎绋嬭Е鍙戯紝闇€鑷 Dispatch 鍒?UI锛?/summary>
    public event Action? StateChanged;

    /// <summary>闃堝€艰秴闄愭姤璀﹂€氱煡</summary>
    public event Action<ThresholdAlarm>? ThresholdExceeded;

    public TestSequenceEngine(
        IMotorController motor,
        ProtocolTimings timings,
        IModbusClient? modbus = null,
        ITorqueTelemetryCache? torqueTelemetryCache = null,
        ITorqueSensorReader? torqueSensorReader = null)
    {
        _motor = motor;
        _timings = timings;
        _modbus = modbus;
        _torqueTelemetryCache = torqueTelemetryCache;
        _torqueSensorReader = torqueSensorReader;
        _motor.DataUpdated += OnDataUpdated;
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _latestData = data;
    }

    public void Start(TestConfig config)
    {
        if (Interlocked.CompareExchange(ref _startFlag, 1, 0) != 0) return;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        CompletedLoops = 0;
        TotalElapsedS = 0;
        HasThresholdAlarm = false;
        LastAlarm = null;
        _currentVelocityCmd = null;
        _currentPositionCmd = null;
        _currentTorqueCmd = null;
        _latestModbusValues = null;
        _latestSensorTelemetry = null;
        _lastAlarmTime.Clear();

        // 鍙湁璁剧疆浜嗚褰曟枃浠惰矾寰勬椂鎵嶆墦寮€璁板綍鍣?
        if (!string.IsNullOrWhiteSpace(config.RecordFilePath))
        {
            var recRegs = config.ModbusEnabled ? config.ModbusRecordRegisters : null;
            _recorder.Open(config.RecordFilePath, config.Mode, recRegs,
                config.ModbusEnabled && config.SensorEnabled);
        }

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        _task?.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task RunAsync(TestConfig config, CancellationToken ct)
    {
        try
        {
            // 纭繚鐢垫満宸蹭娇鑳?
            if (!await _motor.EnableAsync(ct))
            {
                SetState(TestSequenceState.Idle, 0);
                return;
            }

            _runStartTime = DateTime.Now;

            // 鏍规嵁妯″紡璁剧疆瀵瑰簲鐨勬搷浣滄ā寮?
            switch (config.Mode)
            {
                case TestMode.Velocity:
                    await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                    break;
                case TestMode.Position:
                    await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                    // 璁剧疆浣嶇疆妯″紡鍙傛暟
                    if (config.ProfileVelocity > 0)
                        await _motor.SetProfileVelocityAsync(config.ProfileVelocity, ct);
                    if (config.AccelMs > 0)
                        await _motor.SetProfileAccelAsync(config.AccelMs, ct);
                    if (config.DecelMs > 0)
                        await _motor.SetProfileDecelAsync(config.DecelMs, ct);
                    break;
                case TestMode.Torque:
                    await _motor.SetModeAsync(Cia402Mode.ProfileTorque, ct);
                    await _motor.SetTorqueMaxSpeedAsync(config.TorqueMaxSpeed, ct);
                    await _motor.SetTorqueRampAsync(config.TorqueRampMs, ct);
                    break;
            }

            // 甯﹁浇搴忓垪妯″紡锛氭寜姝ラ椹卞姩锛屾瘡姝ヨ瀹氳礋杞藉苟杩愯鎸囧畾鏃堕棿
            if (config.ModbusEnabled && config.DynamometerEnabled && _modbus is not null && config.LoadSteps.Count > 0)
            {
                await RunLoadSequenceAsync(config, ct);
            }
            else
            {
                switch (config.Mode)
                {
                    case TestMode.Velocity:
                        await RunVelocityModeAsync(config, ct);
                        break;
                    case TestMode.Position:
                        await RunPositionModeAsync(config, ct);
                        break;
                    case TestMode.Torque:
                        await RunTorqueModeAsync(config, ct);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { await _motor.StopAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TestSequenceEngine StopAsync failed: {ex}");
            }
            _velocityEngine?.Dispose();
            _velocityEngine = null;
            _positionEngine?.Dispose();
            _positionEngine = null;
            _recorder.Close();
            SetState(TestSequenceState.Idle, 0);
            Interlocked.Exchange(ref _startFlag, 0);
        }
    }

    /// <summary>
    /// 甯﹁浇搴忓垪妯″紡锛氭寜 LoadSteps 椤哄簭鎵ц锛屾瘡姝ュ啓 Modbus 瀵勫瓨鍣ㄨ瀹氳礋杞斤紝
    /// 鐢垫満鎸?config.Mode 鎸佺画杩愯 DurationS 绉掑悗鍒囨崲涓嬩竴姝ワ紝鍏ㄩ儴瀹屾垚鍚庣粨鏉熴€?
    /// </summary>
    private async Task RunLoadSequenceAsync(TestConfig config, CancellationToken ct)
    {
        // 鍏堝惎鍔ㄧ數鏈鸿繍鍔紙鏍规嵁妯″紡锛?
        switch (config.Mode)
        {
            case TestMode.Velocity:
                _velocityEngine = new VelocityCycleEngine(
                    async (rpm, t) => { _currentVelocityCmd = rpm; return await _motor.SetVelocityAsync(rpm, t); },
                    () => _latestData.ActualVelocity,
                    _timings);
                _velocityEngine.StatusChanged += _ => { };
                _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 0);
                break;
            case TestMode.Position:
                _positionEngine = new PositionCycleEngine(
                    async (pos, t) => { _currentPositionCmd = pos; return await _motor.SetPositionAsync(pos, t); },
                    async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
                    async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
                    async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
                    () => _latestData.UserPosition,
                    () => _latestData.ActualVelocity,
                    _timings);
                _positionEngine.StatusChanged += _ => { };
                _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 0,
                    config.ProfileVelocity, config.AccelMs, config.DecelMs);
                break;
            case TestMode.Torque:
                _currentTorqueCmd = config.TargetTorque;
                await _motor.SetTorqueAsync(config.TargetTorque, ct);
                break;
        }

        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));

        for (int i = 0; i < config.LoadSteps.Count && !ct.IsCancellationRequested; i++)
        {
            var step = config.LoadSteps[i];
            _currentLoadStep = step.StepIndex;
            _currentLoadDesc = step.Description;

            // 鍐?Modbus 瀵勫瓨鍣ㄨ瀹氳礋杞?
            try
            {
                var stepSlaveId = step.SlaveId == 0 ? config.DynamometerSlaveId : step.SlaveId;
                await _modbus!.WriteRegisterAsync(stepSlaveId, step.Register, step.Value, ModbusPriority.High, ct);
            }
            catch (Exception ex)
            {
                // Modbus 鍐欏け璐ヤ笉涓柇娴嬭瘯锛岃褰曞埌杩涘害鏂囨湰
                _currentLoadDesc = $"{step.Description}[写入失败:{ex.Message}]";
            }

            SetState(TestSequenceState.Running, step.DurationS);

            // 绛夊緟鏈楠ゆ寔缁椂闂达紝鏈熼棿鎸佺画閲囬泦鏁版嵁
            var stepEnd = DateTime.Now.AddSeconds(step.DurationS);
            var lastCollect = DateTime.MinValue;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

            while (!ct.IsCancellationRequested && DateTime.Now < stepEnd)
            {
                TotalElapsedS  = (DateTime.Now - _runStartTime).TotalSeconds;
                PhaseElapsedS  = step.DurationS - (stepEnd - DateTime.Now).TotalSeconds;
                StateChanged?.Invoke();

                CheckThresholds(config);

                var now = DateTime.Now;
                if (_recorder.IsOpen && now - lastCollect >= collectInterval)
                {
                    await PollPeripheralDataAsync(config, ct);

                    _recorder.Record(step.StepIndex, config.Mode.ToString(), _latestData, TotalElapsedS,
                        _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd,
                        _currentLoadStep, _currentLoadDesc, _latestModbusValues, _latestSensorTelemetry);
                    lastCollect = now;
                }

                await timer.WaitForNextTickAsync(ct);
            }

            CompletedLoops = i + 1;
            StateChanged?.Invoke();
        }
    }

    /// <summary>閫熷害妯″紡锛氭鍙嶈浆寰幆锛屾瘡娆″惊鐜?= 涓€娆″畬鏁存鍙嶈浆鍛ㄦ湡</summary>
    private async Task RunVelocityModeAsync(TestConfig config, CancellationToken ct)
    {
        int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

        _velocityEngine = new VelocityCycleEngine(
            async (rpm, t) =>
            {
                _currentVelocityCmd = rpm;
                return await _motor.SetVelocityAsync(rpm, t);
            },
            () => _latestData.ActualVelocity,
            _timings);

        _velocityEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            // 杩愯闃舵锛氬惎鍔ㄤ竴娆℃鍙嶈浆鍛ㄦ湡锛岀瓑寰呭畬鎴?
            SetState(TestSequenceState.Running, 0);
            _velocityEngine.Start(config.VelocityRpm, config.ForwardMs, config.ReverseMs, config.VelStopMs, 1);
            await WaitForCycleCompleteAsync(ct, loop, config.CollectionTimeS, config,
                "Velocity", () => _velocityEngine is { IsRunning: false });

            if (ct.IsCancellationRequested) break;

            CheckThresholds(config);
            _recorder.Flush();

            CompletedLoops = loop;
            StateChanged?.Invoke();
        }
    }

    /// <summary>绛夊緟寰幆瀹屾垚锛堥€氱敤鏂规硶锛?/summary>
    private async Task WaitForCycleCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS,
        TestConfig config, string mode, Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        var lastCollect = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            CheckThresholds(config);

            var now = DateTime.Now;
            if (_recorder.IsOpen && now - lastCollect >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, mode, _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
                lastCollect = now;
            }

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunPositionModeAsync(TestConfig config, CancellationToken ct)
    {
        int maxLoops = config.LoopCount <= 0 ? int.MaxValue : config.LoopCount;

        _positionEngine = new PositionCycleEngine(
            async (pos, t) =>
            {
                _currentPositionCmd = pos;
                return await _motor.SetPositionAsync(pos, t);
            },
            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
            () => _latestData.UserPosition,
            () => _latestData.ActualVelocity,
            _timings);

        _positionEngine.StatusChanged += status => { };

        for (int loop = 1; loop <= maxLoops && !ct.IsCancellationRequested; loop++)
        {
            SetState(TestSequenceState.Running, 0);
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            await WaitForCycleCompleteAsync(ct, loop, config.CollectionTimeS, config,
                "Position", () => _positionEngine is { IsRunning: false });

            if (ct.IsCancellationRequested) break;

            CheckThresholds(config);
            _recorder.Flush();

            CompletedLoops = loop;
            StateChanged?.Invoke();
        }
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunTorqueModeAsync(TestConfig config, CancellationToken ct)
    {
        SetState(TestSequenceState.Running, 0);
        _currentTorqueCmd = config.TargetTorque;
        await _motor.SetTorqueAsync(config.TargetTorque, ct);

        var interval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(interval);
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (_recorder.IsOpen)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(1, "Torque", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
            }

            CheckThresholds(config);
            await timer.WaitForNextTickAsync(ct);
        }
    }


    /// <summary>绛夊緟浣嶇疆杩愬姩瀹屾垚</summary>
    private async Task WaitForPositionCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS, TestConfig config)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        var lastCollect = DateTime.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            CheckThresholds(config);

            var now = DateTime.Now;
            if (_recorder.IsOpen && now - lastCollect >= collectInterval)
            {
                await PollPeripheralDataAsync(config, ct);
                _recorder.Record(loop, "Position", _latestData, TotalElapsedS,
                    _currentVelocityCmd, _currentPositionCmd, _currentTorqueCmd, 0, "",
                    _latestModbusValues, _latestSensorTelemetry);
                lastCollect = now;
            }

            if (_positionEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private async Task PollPeripheralDataAsync(TestConfig config, CancellationToken ct)
    {
        if (!config.ModbusEnabled || _modbus is null)
        {
            _latestModbusValues = null;
            _latestSensorTelemetry = null;
            return;
        }

        if (config.SensorEnabled)
        {
            if (_torqueTelemetryCache is not null
                && _torqueTelemetryCache.TryGetLatest(config.SensorSlaveId, out var cachedReading, out var sampledAtUtc)
                && DateTime.UtcNow - sampledAtUtc <= SensorTelemetryCacheMaxAge)
            {
                _latestSensorTelemetry = cachedReading;
            }
            else if (_torqueSensorReader is not null)
            {
                try
                {
                    _latestSensorTelemetry = await _torqueSensorReader.ReadAsync(config.SensorSlaveId, ct);
                }
                catch
                {
                    _latestSensorTelemetry = null;
                }
            }
            else
            {
                _latestSensorTelemetry = null;
            }
        }
        else
        {
            _latestSensorTelemetry = null;
        }

        if (config.ModbusRecordRegisters.Count > 0)
        {
            try
            {
                byte recordSlaveId = config.SensorEnabled ? config.SensorSlaveId : config.DynamometerSlaveId;
                _latestModbusValues = await _modbus.ReadHoldingRegistersAsync(
                    recordSlaveId,
                    config.ModbusRecordRegisters[0],
                    (ushort)config.ModbusRecordRegisters.Count, ModbusPriority.Normal, ct);
            }
            catch
            {
                _latestModbusValues = null;
            }
        }
        else
        {
            _latestModbusValues = null;
        }
    }

    /// <summary>妫€鏌ラ槇鍊煎苟瑙﹀彂鎶ヨ</summary>
    private void CheckThresholds(TestConfig config)
    {
        var data = _latestData;

        // 鐢垫祦 (A) = 瀹為檯鐢垫祦 脳 0.1
        double currentA = data.ActualCurrent * 0.1;
        if (currentA > config.CurrentThreshold)
        {
            var alarm = new ThresholdAlarm("鐢垫祦", currentA, config.CurrentThreshold);
            TriggerAlarm(alarm);
        }

        // 杞煩 (%) = 瀹為檯杞煩 / 10 (鍋囪 1000 = 100%)
        double torquePct = data.ActualTorque / 10.0;
        if (torquePct > config.TorqueThreshold)
        {
            var alarm = new ThresholdAlarm("杞煩", torquePct, config.TorqueThreshold);
            TriggerAlarm(alarm);
        }

        // 娓╁害 (鈩? - 鍙栫嚎鍦堟俯搴﹀拰妯″潡娓╁害鐨勬渶澶у€?
        double maxTemp = Math.Max(data.CoilTemperature, data.ModuleTemperature);
        if (maxTemp > config.TemperatureThreshold)
        {
            var alarm = new ThresholdAlarm("娓╁害", maxTemp, config.TemperatureThreshold);
            TriggerAlarm(alarm);
        }

        // 姣嶇嚎鐢靛帇 (V) 鈥?BusVoltage=0 琛ㄧず鏁版嵁鏈氨缁紝璺宠繃妫€娴?
        if (data.BusVoltage > 0)
        {
            if (data.BusVoltage < config.VoltageMinThreshold)
            {
                var alarm = new ThresholdAlarm("BusVoltageLow", data.BusVoltage, config.VoltageMinThreshold);
                TriggerAlarm(alarm);
            }
            else if (data.BusVoltage > config.VoltageMaxThreshold)
            {
                var alarm = new ThresholdAlarm("BusVoltageHigh", data.BusVoltage, config.VoltageMaxThreshold);
                TriggerAlarm(alarm);
            }
        }
    }

    private void TriggerAlarm(ThresholdAlarm alarm)
    {
        HasThresholdAlarm = true;
        LastAlarm = alarm;

        var now = DateTime.Now;
        if (_lastAlarmTime.TryGetValue(alarm.Type, out var last) && now - last < AlarmCooldown)
            return;

        _lastAlarmTime[alarm.Type] = now;
        ThresholdExceeded?.Invoke(alarm);
    }

    private void SetState(TestSequenceState s, double totalS)
    {
        State = s;
        PhaseElapsedS = 0;
        PhaseTotalS = totalS;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _task?.Wait(TimeSpan.FromSeconds(2));
        _cts?.Dispose();
        _motor.DataUpdated -= OnDataUpdated;
        _velocityEngine?.Dispose();
        _positionEngine?.Dispose();
        _recorder.Dispose();
    }
}
