using System.Globalization;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Parameters;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Protocols;
using MotorTester.Core.Safety;
using System.IO;

namespace MotorTester.Core.TestSequence;


public enum TestSequenceState
{
    Idle,
    Running,
}

public enum TestSequenceStopReason
{
    None,
    Completed,
    ManualStopped,
    ThresholdExceeded,
    Exception,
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
    private readonly ICanOpenRouter? _router;
    private readonly ICanBus? _canBus;
    private readonly ISdoClient? _sdo;
    private readonly ISdoSnapshotStore _sdoSnapshotStore;
    private readonly ISdoTelemetryService _sdoTelemetryService;
    private bool _isEepromTest;
    private bool _eepromZeroTestEnabled;
    private static readonly byte[] EepromSaveSignature = [0x73, 0x61, 0x76, 0x65];
    private static readonly SdoRequestOptions EepromSdoOptions =
        new(Priority: SdoPriority.High, Owner: "TestSequence.Eeprom");
    private readonly ITorqueTelemetryCache? _torqueTelemetryCache;
    private readonly Func<IDisposable>? _enterModbusWritePriorityScope;
    private readonly ProtocolTimings  _timings;

    private readonly RequestIntervalGate _dynamometerWriteGate = new(TimeSpan.FromMilliseconds(100));
    private readonly RelayModuleExecutor _relayExecutor = new();
    private readonly TestDataRecorder _recorder = new();
    private readonly ThresholdDetector _thresholdDetector = new();
    private MotorRealtimeData _latestData = MotorRealtimeData.Empty;
    private DateTime _lastCollectUtc = DateTime.MinValue;

    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private int _startFlag; // 0=绌洪棽, 1=杩愯涓?
    private volatile bool _manualStopRequested;

    private VelocityCycleEngine? _velocityEngine;
    private PositionCycleEngine? _positionEngine;

    private DateTime _runStartTime;
    private TestMode? _activeLoadStepMode;

    // Current load-step metadata (used by recorder).
    private int _currentLoadStep;
    private string _currentLoadDesc = "";
    private double? _currentSequenceTorqueSetting;
    // Latest Modbus polling values.
    private ushort[]? _latestModbusValues;
    // Latest torque-sensor telemetry values.
    private TorqueSensorReading? _latestSensorTelemetry;
    private ThresholdSettings _thresholdSettings = new();
    private bool _thresholdTriggered;
    private uint _lastAlarmCode;
    private bool _recordInternalEncoder;
    private bool _suspendTimeSampling;
    private IDisposable? _telemetryLease;
    private HashSet<string> _timeRecordFields = new(StringComparer.Ordinal);
    private HashSet<string> _powerCycleRecordFields = new(StringComparer.Ordinal);

    public TestSequenceState State { get; private set; } = TestSequenceState.Idle;
    public int CompletedLoops { get; private set; }
    public double PhaseElapsedS { get; private set; }
    public double PhaseTotalS { get; private set; }
    public double TotalElapsedS { get; private set; }
    public bool HasThresholdAlarm { get; private set; }
    public ThresholdViolation? LastAlarm { get; private set; }
    public TestSequenceStopReason StopReason { get; private set; } = TestSequenceStopReason.None;

    /// <summary>鐘舵€?杩涘害鍙樺寲閫氱煡锛堝悗鍙扮嚎绋嬭Е鍙戯紝闇€鑷 Dispatch 鍒?UI锛?/summary>
    public event Action? StateChanged;

    /// <summary>闃堝€艰秴闄愭姤璀﹂€氱煡</summary>
    public event Action<ThresholdViolation>? ThresholdExceeded;

    /// <summary>运行日志通知（后台线程触发，需自行 Dispatch 到 UI）</summary>
    public event Action<string>? LogMessage;

    public TestSequenceEngine(
        IMotorController motor,
        ProtocolTimings timings,
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetryService,
        IModbusClient? modbus = null,
        ICanOpenRouter? router = null,
        ICanBus? canBus = null,
        ITorqueTelemetryCache? torqueTelemetryCache = null,
        Func<IDisposable>? enterModbusWritePriorityScope = null,
        ISdoClient? sdoClient = null)
    {
        _motor = motor;
        _timings = timings;

        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetryService = sdoTelemetryService;
        _modbus = modbus;
        _router = router;
        _canBus = canBus;
        _sdo = sdoClient;
        _torqueTelemetryCache = torqueTelemetryCache;
        _enterModbusWritePriorityScope = enterModbusWritePriorityScope;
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
        StopReason = TestSequenceStopReason.None;
        _manualStopRequested = false;
        _latestModbusValues = null;
        _latestSensorTelemetry = null;
        _currentSequenceTorqueSetting = null;
        _thresholdSettings = config.Thresholds;
        _thresholdTriggered = false;
        _latestData = new MotorRealtimeData();
        _lastAlarmCode = 0;
        _isEepromTest = config.Mode == TestMode.Eeprom;
        _eepromZeroTestEnabled = config.Mode == TestMode.Eeprom && config.EepromZeroTestEnabled;
        _suspendTimeSampling = false;
        _lastCollectUtc = DateTime.MinValue;
        var timeOnlyFields = config.RecordFields
            .Where(f => !config.PowerCycleRecordFields.Contains(f))
            .ToList();
        // 仅当用户没有勾选任何"记录"以及任何"上下电记录"时，才默认全量时间采集
        var defaultTimeToAll = timeOnlyFields.Count == 0 && config.PowerCycleRecordFields.Count == 0;
        _timeRecordFields = BuildRecordFieldSet(timeOnlyFields, defaultToAll: defaultTimeToAll);
        _powerCycleRecordFields = BuildRecordFieldSet(config.PowerCycleRecordFields, defaultToAll: false);
        var effectiveRecordFields = _timeRecordFields
            .Concat(_powerCycleRecordFields)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (effectiveRecordFields.Count == 0)
            effectiveRecordFields = [.. TestDataRecorder.AllFields];

        _recordInternalEncoder = effectiveRecordFields.Contains("InternalEncoder", StringComparer.Ordinal);

        // 只有配置了记录文件路径时才打开记录器（EEPROM 测试不记录时间数据）
        if (!_isEepromTest && !string.IsNullOrWhiteSpace(config.RecordFilePath))
        {
            _recorder.Open(config.RecordFilePath, config.Mode, effectiveRecordFields, null,
                config.DynamometerEnabled && config.LoadSteps.Count > 0);
            _recorder.SetUserTorque(config.UserSetTorqueNm);
        }

        _task = RunAsync(config, _cts.Token);
    }

    public void Stop()
    {
        _manualStopRequested = true;
        Log("收到停止请求。");
        // 1. 先停循环引擎，阻止继续发速度指令
        _velocityEngine?.Stop();
        _positionEngine?.Stop();
        // 2. 再取消测试 CTS，使轮询循环退出
        _cts?.Cancel();
        // 3. 立即发送电机停止命令，不等引擎当前周期（仅参数写入的 EEPROM 测试不操作电机）
        if (!_isEepromTest || _eepromZeroTestEnabled)
            _ = _motor.StopAsync();
    }

    private async Task RunAsync(TestConfig config, CancellationToken ct)
    {
        try
        {
            Log($"耐久测试开始：节点=0x{config.NodeId:X2}，模式={config.Mode}");
            if (config.NodeId == 0)
                throw new InvalidOperationException("NodeId 必须在 1~127 范围内。");
            if (config.Mode == TestMode.Eeprom)
            {
                await RunEepromTestAsync(config, ct);
                StopReason = TestSequenceStopReason.Completed;
                return;
            }
            _telemetryLease?.Dispose();
            _telemetryLease = null;
            // 始终注册 SDO 遥测，确保 RefreshMotorTelemetryAsync 能从快照读取数据
            _telemetryLease = _sdoTelemetryService.RegisterNode(config.NodeId, "TestSequenceEngine");
            if (_recordInternalEncoder)
                Log("已启用 SDO 遥测（含内部编码器）。");
            else
                Log("已启用 SDO 遥测。");

            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);

            // 纭繚鐢垫満宸蹭娇鑳?
            if (!await _motor.EnableAsync(ct))
            {
                Log("电机使能失败，测试未启动。");
                StopReason = TestSequenceStopReason.Exception;
                SetState(TestSequenceState.Idle, 0);
                return;
            }
            Log("电机上使能成功。");

            _runStartTime = DateTime.Now;

            var isLoadSequenceMode = config.ModbusEnabled
                                     && config.DynamometerEnabled
                                     && _modbus is not null
                                     && config.LoadSteps.Count > 0;

            if (!isLoadSequenceMode)
            {
                // 非负载序列：按全局模式初始化
                switch (config.Mode)
                {
                    case TestMode.Velocity:
                        Log("配置速度模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct);
                        if (config.VelocityAccelMs > 0)
                            await _motor.SetVelocityAccelAsync(config.VelocityAccelMs, ct);
                        if (config.VelocityDecelMs > 0)
                            await _motor.SetVelocityDecelAsync(config.VelocityDecelMs, ct);
                        break;
                    case TestMode.Position:
                        Log("配置位置模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfilePosition, ct);
                        if (config.ProfileVelocity > 0)
                            await _motor.SetProfileVelocityAsync(config.ProfileVelocity, ct);
                        if (config.AccelMs > 0)
                            await _motor.SetProfileAccelAsync(config.AccelMs, ct);
                        if (config.DecelMs > 0)
                            await _motor.SetProfileDecelAsync(config.DecelMs, ct);
                        break;
                    case TestMode.Torque:
                        Log("配置力矩模式参数。");
                        await _motor.SetModeAsync(Cia402Mode.ProfileTorque, ct);
                        await _motor.SetTorqueMaxSpeedAsync(config.TorqueMaxSpeed, ct);
                        await _motor.SetTorqueRampAsync(config.TorqueRampMs, ct);
                        break;
                }
            }

            // 负载序列：按步骤模式执行
            if (isLoadSequenceMode)
            {
                var cycleText = config.LoadSequenceCycles == 0
                    ? "无限"
                    : config.LoadSequenceCycles.ToString(CultureInfo.InvariantCulture);
                Log($"进入负载序列模式，步骤数={config.LoadSteps.Count}，循环次数={cycleText}。");
                await RunLoadSequenceAsync(config, ct);
            }
            else
            {
                switch (config.Mode)
                {
                    case TestMode.Velocity:
                        Log("进入速度模式执行。");
                        await RunVelocityModeAsync(config, ct);
                        break;
                    case TestMode.Position:
                        Log("进入位置模式执行。");
                        await RunPositionModeAsync(config, ct);
                        break;
                    case TestMode.Torque:
                        Log("进入力矩模式执行。");
                        await RunTorqueModeAsync(config, ct);
                        break;
                }
            }

            StopReason = TestSequenceStopReason.Completed;
        }
        catch (OperationCanceledException)
        {
            StopReason = _thresholdTriggered
                ? TestSequenceStopReason.ThresholdExceeded
                : (_manualStopRequested ? TestSequenceStopReason.ManualStopped : TestSequenceStopReason.Completed);
            Log("测试任务已取消。");
        }
        catch (Exception ex)
        {
            StopReason = TestSequenceStopReason.Exception;
            Log($"测试异常终止：{ex.Message}");
        }
        finally
        {
            // 仅正常结束时需停电机；手动停止已在 Stop() 中提前发送停止命令（EEPROM 测试不操作电机）
            if (!_manualStopRequested && !_isEepromTest)
            {
                try { await _motor.StopAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log($"停止电机失败：{ex.Message}");
                    System.Diagnostics.Debug.WriteLine($"TestSequenceEngine StopAsync failed: {ex}");
                }
            }
            _velocityEngine?.Dispose();
            _velocityEngine = null;
            _positionEngine?.Dispose();
            _positionEngine = null;
            _telemetryLease?.Dispose();
            _telemetryLease = null;
            _recorder.Close();
            Log(_isEepromTest ? "测试结束。" : "测试结束，电机已停止。");
            SetState(TestSequenceState.Idle, 0);
            var thresholdAlarm = HasThresholdAlarm ? LastAlarm : null;
            Interlocked.Exchange(ref _startFlag, 0);
            if (thresholdAlarm is not null)
                NotifyThresholdExceeded(thresholdAlarm);
        }
    }

    private sealed record EepromParamItem(
        ushort Index, byte SubIndex, long Value1, long Value2,
        ParameterDefinition? Definition, byte[] Encoded1, byte[] Encoded2);

    /// <summary>
    /// EEPROM 掉电保存测试，支持两种方式（可同时勾选，同轮串行执行）：
    /// 1) 写入指定参数：按 CSV 写入参数（值/值2 按轮次奇偶交替）→ 写 0x1010:01 保存 → 断电/上电 → 回读逐项对比；
    /// 2) 记录零点：0x6098=0x23 记录当前位置为零点 → 断电/上电 → 回读 0x6064 对比 |位置| ≤ 误差；
    ///    校验通过后按设定速度/时长运行（奇正偶反），停止并检测到零速后进入下一轮。
    /// 任一项不一致/超差立即停止并报明细。
    /// </summary>
    private async Task RunEepromTestAsync(TestConfig config, CancellationToken ct)
    {
        if (_sdo is null)
            throw new InvalidOperationException("EEPROM 测试失败：SDO 客户端未初始化。");
        if (_modbus is null)
            throw new InvalidOperationException("EEPROM 测试失败：Modbus 未连接。");
        if (_router is null || _canBus is null)
            throw new InvalidOperationException("EEPROM 测试失败：CAN 通道或路由未就绪。");
        if (!config.RelayEnabled)
            throw new InvalidOperationException("EEPROM 测试失败：继电器模块未启用。");

        var writeParams = config.EepromWriteParamsEnabled;
        var zeroTest = config.EepromZeroTestEnabled;
        if (!writeParams && !zeroTest)
            throw new InvalidOperationException("EEPROM 测试失败：未勾选任何测试方式。");

        var items = new List<EepromParamItem>();
        if (writeParams)
        {
            if (string.IsNullOrWhiteSpace(config.EepromCsvPath))
                throw new InvalidOperationException("EEPROM 测试失败：未选择参数 CSV 文件。");

            var allRows = ParameterCsvImportFile.Parse(config.EepromCsvPath);
            var skippedZeroOffset = allRows.Count(r => r.Index == 0x2006);
            var rows = allRows
                .Where(r => r.Index != 0x2006)
                .GroupBy(r => (r.Index, r.SubIndex))
                .Select(g => g.Last())
                .ToList();
            if (rows.Count == 0)
                throw new InvalidOperationException("EEPROM 测试失败：CSV 中没有可导入参数（0x2006 已跳过）。");

            if (skippedZeroOffset > 0)
                Log($"EEPROM 测试：已跳过 0x2006 零点偏移值 {skippedZeroOffset} 项。");

            foreach (var row in rows)
            {
                if (!ParameterCsvImportFile.TryParseValue(row.ValueText, out var value1))
                    throw new InvalidOperationException(
                        $"EEPROM 测试 CSV 值无效：0x{row.Index:X4}:{row.SubIndex:X2} = {row.ValueText}");

                var value2Text = row.EffectiveValueText2;
                if (!ParameterCsvImportFile.TryParseValue(value2Text, out var value2))
                    throw new InvalidOperationException(
                        $"EEPROM 测试 CSV 值2无效：0x{row.Index:X4}:{row.SubIndex:X2} = {value2Text}");

                var definition = ParameterRegistry.Current.FirstOrDefault(
                    d => d.Index == row.Index && d.SubIndex == row.SubIndex);
                items.Add(new EepromParamItem(
                    row.Index, row.SubIndex, value1, value2, definition,
                    EncodeEepromValue(value1, definition),
                    EncodeEepromValue(value2, definition)));
            }
        }

        var zeroTolerance = Math.Max(0, config.EepromZeroTolerance);
        var relayConfig = config.RelayModule.Normalize();
        var cycleTarget = Math.Max(0, config.EepromLoopCount);
        _runStartTime = DateTime.Now;
        CompletedLoops = 0;
        TotalElapsedS = 0;
        PhaseElapsedS = 0;
        PhaseTotalS = 0;
        SetState(TestSequenceState.Running, 0);

        var modeSummary = (writeParams, zeroTest) switch
        {
            (true, true) => $"写入参数({items.Count}项)+记录零点(±{zeroTolerance})",
            (true, false) => $"写入参数({items.Count}项)",
            _ => $"记录零点(±{zeroTolerance})"
        };
        Log($"EEPROM 测试开始：节点=0x{config.NodeId:X2}，方式={modeSummary}，" +
            $"循环={(cycleTarget == 0 ? "无限" : cycleTarget.ToString(CultureInfo.InvariantCulture))}，" +
            $"保存后断电延时={relayConfig.OffDelayMs}ms。");

        await WaitWithTimeoutAsync(
            token => WaitHeartbeatAndActivateIfNeededAsync(config.NodeId, token),
            TimeSpan.FromSeconds(30),
            "等待节点心跳",
            ct);

        var cycle = 0;
        while (!ct.IsCancellationRequested && (cycleTarget == 0 || cycle < cycleTarget))
        {
            cycle++;
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            if (writeParams)
            {
                bool useSecondValue = (cycle % 2) == 0;
                Log($"EEPROM 第 {cycle} 轮：开始写入 {items.Count} 项参数（使用值列{(useSecondValue ? "2" : "1")}）。");
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var encoded = useSecondValue ? item.Encoded2 : item.Encoded1;
                    var write = await _sdo.WriteAsync(
                        config.NodeId,
                        new OdAddress(item.Index, item.SubIndex),
                        encoded,
                        EepromSdoOptions,
                        ct);
                    if (!write.Success)
                        throw new InvalidOperationException(
                            $"EEPROM 第 {cycle} 轮写入 0x{item.Index:X4}:{item.SubIndex:X2} 失败：中止码 0x{(uint)write.AbortCode:X8}");
                }

                ct.ThrowIfCancellationRequested();
                var save = await _sdo.WriteAsync(
                    config.NodeId,
                    new OdAddress(0x1010, 0x01),
                    EepromSaveSignature,
                    EepromSdoOptions,
                    ct);
                if (!save.Success)
                    throw new InvalidOperationException(
                        $"EEPROM 第 {cycle} 轮保存参数失败(0x1010:01)：中止码 0x{(uint)save.AbortCode:X8}");

                Log($"EEPROM 第 {cycle} 轮：参数写入并保存完成。");
            }

            if (zeroTest)
            {
                ct.ThrowIfCancellationRequested();
                Log($"EEPROM 第 {cycle} 轮：记录当前位置为零点(0x6098=0x23)...");
                if (!await _motor.HomingSetCurrentAsync(ct))
                    throw new InvalidOperationException($"EEPROM 第 {cycle} 轮记录当前位置为零点失败。");
                await Task.Delay(100, ct);
                Log($"EEPROM 第 {cycle} 轮：记录当前位置为零点完成。");
            }

            Log($"EEPROM 第 {cycle} 轮：延时 {relayConfig.OffDelayMs}ms 后断电。");
            await Task.Delay(relayConfig.OffDelayMs, ct);

            var relayOff = false;
            IDisposable? priorityScope = null;
            try
            {
                priorityScope = _enterModbusWritePriorityScope?.Invoke();
                Log($"EEPROM 第 {cycle} 轮：继电器断电。");
                await _relayExecutor.WriteOffAsync(_modbus, relayConfig, ModbusPriority.High, ct);
                relayOff = true;
                await Task.Delay(relayConfig.OffDelayMs, ct);
                Log($"EEPROM 第 {cycle} 轮：继电器上电。");
                await _relayExecutor.WriteOnAsync(_modbus, relayConfig, ModbusPriority.High, ct);
                relayOff = false;
            }
            finally
            {
                priorityScope?.Dispose();
                if (relayOff)
                {
                    try
                    {
                        await _relayExecutor.WriteOnAsync(_modbus, relayConfig, ModbusPriority.High, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        Log($"EEPROM 第 {cycle} 轮：停止时恢复继电器上电失败：{ex.Message}");
                    }
                }
            }

            Log($"EEPROM 第 {cycle} 轮：等待上电后节点通信恢复。");
            await WaitWithTimeoutAsync(
                token => WaitHeartbeatAndActivateIfNeededAsync(config.NodeId, token),
                TimeSpan.FromSeconds(30),
                "等待上电后心跳",
                ct);
            await Task.Delay(100, ct);

            if (writeParams)
            {
                bool useSecondValue = (cycle % 2) == 0;
                Log($"EEPROM 第 {cycle} 轮：开始回读校验 {items.Count} 项参数（比对值列{(useSecondValue ? "2" : "1")}）。");
                foreach (var item in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = await _sdo.ReadAsync(
                        config.NodeId,
                        new OdAddress(item.Index, item.SubIndex),
                        EepromSdoOptions,
                        ct);
                    if (!read.Success || read.Data is null || read.Data.Length == 0)
                        throw new InvalidOperationException(
                            $"EEPROM 第 {cycle} 轮回读 0x{item.Index:X4}:{item.SubIndex:X2} 失败：中止码 0x{(uint)read.AbortCode:X8}");

                    var expectedValue = useSecondValue ? item.Value2 : item.Value1;
                    var actual = DecodeEepromReadValue(read.Data, item.Definition, expectedValue);
                    if (actual != expectedValue)
                        throw new InvalidOperationException(
                            $"EEPROM 第 {cycle} 轮参数校验不一致：0x{item.Index:X4}:{item.SubIndex:X2} " +
                            $"写入={expectedValue} 回读={actual}（回读字节 {Convert.ToHexString(read.Data)}）");
                }
            }

            if (zeroTest)
            {
                ct.ThrowIfCancellationRequested();
                Log($"EEPROM 第 {cycle} 轮：回读当前位置(0x6064)校验零点...");
                var read = await _sdo.ReadAsync(
                    config.NodeId,
                    Cia402ObjectDictionary.UserPosition,
                    EepromSdoOptions,
                    ct);
                if (!read.Success || read.Data is null || read.Data.Length < 4)
                    throw new InvalidOperationException(
                        $"EEPROM 第 {cycle} 轮读取当前位置(0x6064)失败：中止码 0x{(uint)read.AbortCode:X8}");

                var actualPosition = BitConverter.ToInt32(PadLittleEndian(read.Data, 4), 0);
                if (Math.Abs((long)actualPosition) > zeroTolerance)
                    throw new InvalidOperationException(
                        $"EEPROM 第 {cycle} 轮零点校验失败：当前位置={actualPosition}，允许范围=±{zeroTolerance}");

                Log($"EEPROM 第 {cycle} 轮：零点校验通过，位置={actualPosition}（允许 ±{zeroTolerance}）。");
                await RunEepromZeroMoveAsync(config, cycle, ct);
            }

            CompletedLoops = cycle;
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();

            var passed = new List<string>();
            if (writeParams) passed.Add($"{items.Count} 项参数回读一致");
            if (zeroTest) passed.Add("零点位置在误差范围内");
            Log($"EEPROM 第 {cycle} 轮通过：{string.Join("，", passed)}。");
        }

        Log(cycleTarget == 0
            ? $"EEPROM 测试已停止（已完成 {CompletedLoops} 轮）。"
            : $"EEPROM 测试完成：共 {CompletedLoops} 轮全部通过。");
    }

    private async Task RunEepromZeroMoveAsync(TestConfig config, int cycle, CancellationToken ct)
    {
        int velocity = config.EepromMoveVelocity;
        int durationMs = config.EepromMoveDurationMs;
        if (durationMs <= 0)
        {
            Log($"EEPROM 第 {cycle} 轮：移动时长为 {durationMs}ms（未启用），跳过速度移动。");
            return;
        }
        if (velocity <= 0)
        {
            Log($"EEPROM 第 {cycle} 轮：移动速度为 {velocity}rpm（未启用），跳过速度移动。");
            return;
        }

        bool forward = (cycle % 2) == 1;
        int targetVelocity = forward ? velocity : -velocity;
        Log($"EEPROM 第 {cycle} 轮：切换到速度模式移动（{(forward ? "正向" : "反向")} {targetVelocity}rpm，时长 {durationMs}ms）。");

        if (!await _motor.SetModeAsync(Cia402Mode.ProfileVelocity, ct))
            throw new InvalidOperationException($"EEPROM 第 {cycle} 轮切换速度模式失败。");
        if (!await _motor.EnableAsync(ct))
            throw new InvalidOperationException($"EEPROM 第 {cycle} 轮使能电机失败。");
        if (!await _motor.SetVelocityAsync(targetVelocity, ct))
            throw new InvalidOperationException($"EEPROM 第 {cycle} 轮下发移动速度失败。");

        await Task.Delay(durationMs, ct);

        if (!await _motor.StopAsync(ct))
            throw new InvalidOperationException($"EEPROM 第 {cycle} 轮停止电机失败。");

        int zeroThreshold = Math.Max(0, _timings.VelocityZeroThresholdRpm);
        int timeoutMs = Math.Max(100, _timings.VelocityZeroTimeoutMs);
        int pollMs = Math.Max(10, _timings.VelocityZeroPollingMs);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        bool zeroDetected = false;
        short lastVelocity = 0;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var read = await _sdo!.ReadAsync(
                config.NodeId,
                new OdAddress(0x3000, 0x00),
                EepromSdoOptions,
                ct);
            if (read.Success && read.Data is { Length: >= 2 })
            {
                lastVelocity = BitConverter.ToInt16(read.Data, 0);
                if (Math.Abs((int)lastVelocity) <= zeroThreshold)
                {
                    zeroDetected = true;
                    break;
                }
            }

            await Task.Delay(pollMs, ct);
        }

        if (zeroDetected)
            Log($"EEPROM 第 {cycle} 轮：速度移动完成，已检测到零速（{lastVelocity}rpm）。");
        else
            Log($"EEPROM 第 {cycle} 轮：等待零速超时（{timeoutMs}ms，最近速度={lastVelocity}rpm），继续下一轮。");
    }

    private static byte[] EncodeEepromValue(long value, ParameterDefinition? definition)
    {
        if (definition is not null)
        {
            return definition.DataType switch
            {
                ParameterDataType.Int8 => [(byte)(sbyte)value],
                ParameterDataType.UInt8 => [(byte)value],
                ParameterDataType.Int16 => BitConverter.GetBytes((short)value),
                ParameterDataType.UInt16 => BitConverter.GetBytes((ushort)value),
                ParameterDataType.UInt32 => BitConverter.GetBytes((uint)value),
                _ => BitConverter.GetBytes((int)value)
            };
        }

        if (value is >= short.MinValue and <= ushort.MaxValue)
            return value < 0
                ? BitConverter.GetBytes((short)value)
                : BitConverter.GetBytes((ushort)value);

        if (value is >= int.MinValue and <= uint.MaxValue)
            return value < 0
                ? BitConverter.GetBytes((int)value)
                : BitConverter.GetBytes((uint)value);

        return BitConverter.GetBytes(value);
    }

    private static long DecodeEepromReadValue(byte[] data, ParameterDefinition? definition, long expected)
    {
        if (definition is not null)
        {
            return definition.DataType switch
            {
                ParameterDataType.Int8 => data.Length >= 1 ? (sbyte)data[0] : 0,
                ParameterDataType.UInt8 => data.Length >= 1 ? data[0] : 0,
                ParameterDataType.Int16 => BitConverter.ToInt16(PadLittleEndian(data, 2), 0),
                ParameterDataType.UInt16 => BitConverter.ToUInt16(PadLittleEndian(data, 2), 0),
                ParameterDataType.UInt32 => BitConverter.ToUInt32(PadLittleEndian(data, 4), 0),
                _ => BitConverter.ToInt32(PadLittleEndian(data, 4), 0)
            };
        }

        return data.Length switch
        {
            1 => expected < 0 ? (sbyte)data[0] : data[0],
            2 => expected < 0 ? BitConverter.ToInt16(PadLittleEndian(data, 2), 0) : BitConverter.ToUInt16(PadLittleEndian(data, 2), 0),
            4 => expected < 0 ? BitConverter.ToInt32(PadLittleEndian(data, 4), 0) : BitConverter.ToUInt32(PadLittleEndian(data, 4), 0),
            _ => data.Length > 4
                ? (expected < 0 ? BitConverter.ToInt32(data, 0) : BitConverter.ToUInt32(data, 0))
                : 0
        };
    }

    private static byte[] PadLittleEndian(byte[] data, int size)
    {
        if (data.Length == size) return data;
        var buffer = new byte[size];
        Array.Copy(data, buffer, Math.Min(size, data.Length));
        return buffer;
    }

    /// <summary>
    /// 负载序列模式：按 LoadSteps 顺序执行。
    /// 每个步骤按小时运行；时间仅作为边界，必须先完成一个完整运动周期，
    /// 再判断是否超时并进入下一步骤。
    /// </summary>
    private async Task RunLoadSequenceAsync(TestConfig config, CancellationToken ct)
    {
        _activeLoadStepMode = null;
        var cycleTarget = Math.Max(0, config.LoadSequenceCycles);
        var currentCycle = 0;

        while (!ct.IsCancellationRequested && (cycleTarget == 0 || currentCycle < cycleTarget))
        {
            currentCycle++;
            Log(cycleTarget == 0
                ? $"负载序列第 {currentCycle} 轮开始。"
                : $"负载序列第 {currentCycle}/{cycleTarget} 轮开始。");

            for (int i = 0; i < config.LoadSteps.Count && !ct.IsCancellationRequested; i++)
            {
                var step = config.LoadSteps[i];
                var stepMode = step.Mode ?? config.Mode;
                var stepModeText = stepMode.ToString();
                _currentLoadStep = step.StepIndex;
                _currentLoadDesc = step.Description;
                _currentSequenceTorqueSetting = step.TargetTorqueNm ?? step.Value;
                Log($"步骤 {step.StepIndex} 开始：模式={stepMode}，时长={step.DurationHours:F3}h，描述={step.Description}");

                // 写 Modbus 负载（可失败，失败不阻塞电机侧）
                try
                {
                    var stepSlaveId = step.SlaveId == 0 ? config.DynamometerSlaveId : step.SlaveId;
                    var stepRegister = step.Register == 0 ? config.DynamometerTorqueRegister : step.Register;
                    ushort writeValue = step.Value;
                    Log($"步骤 {step.StepIndex}：准备写入负载，Slave={stepSlaveId} Register=0x{stepRegister:X4} 初始值={writeValue}");
                    if (step.TargetTorqueNm is double targetTorqueNm)
                    {
                        if (!TryMapDynamometerStep(config.DynamometerTorqueTable, targetTorqueNm, out writeValue, out var mappedTorqueNm))
                        {
                            if (config.DynamometerTorqueTable.Count == 0)
                                throw new InvalidOperationException("当前步骤使用了 TargetTorqueNm，但未加载有效量程表。");

                            var minTorqueNm = config.DynamometerTorqueTable.Min(p => p.TorqueNm);
                            var maxTorqueNm = config.DynamometerTorqueTable.Max(p => p.TorqueNm);
                            throw new InvalidOperationException(
                                $"当前设置值超量程: 目标扭矩={targetTorqueNm:F3}Nm, 量程表范围={minTorqueNm:F3}~{maxTorqueNm:F3}Nm");
                        }

                        _currentLoadDesc = $"{step.Description}[目标={targetTorqueNm:F3}Nm, 阶数={writeValue}, 表值={mappedTorqueNm:F3}Nm]";
                        Log($"步骤 {step.StepIndex}：目标扭矩 {targetTorqueNm:F3}Nm 映射为阶数 {writeValue}（表值 {mappedTorqueNm:F3}Nm）");
                    }

                    await WriteDynamometerStepWithRetryAsync(stepSlaveId, stepRegister, writeValue, ct);
                    Log($"步骤 {step.StepIndex}：负载写入成功。");
                }
                catch (Exception ex)
                {
                    // Modbus 写失败仅告警，不中断耐久测试主流程
                    _currentLoadDesc = $"{step.Description}[写入失败:{ex.Message}]";
                    Log($"步骤 {step.StepIndex}：负载写入失败，继续执行。原因：{ex.Message}");
                }

                var stepDuration = TimeSpan.FromHours(step.DurationHours);
                var stepStart = DateTime.Now;
                SetState(TestSequenceState.Running, stepDuration.TotalSeconds);
                await ConfigureLoadStepModeAsync(config, step, stepMode, ct);

                switch (stepMode)
                {
                    case TestMode.Velocity:
                    {
                        var stepVelocityMotionMode = step.VelocityMotionMode ?? config.VelocityMotionMode;
                        var stepVelocityRpm = step.VelocityRpm ?? config.VelocityRpm;
                        var stepForwardSeconds = step.VelocityForwardSeconds ?? config.ForwardSeconds;
                        var stepReverseSeconds = step.VelocityReverseSeconds ?? config.ReverseSeconds;
                        var stepStopMs = step.VelocityStopMs ?? config.VelStopMs;

                        if (stepVelocityMotionMode == VelocityMotionMode.SingleDirection)
                        {
                            Log($"步骤 {step.StepIndex}：单方向速度运行，转速={stepVelocityRpm}rpm。");
                            await _motor.SetVelocityAsync(stepVelocityRpm, ct);
                            await WaitForLoadStepBoundaryAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration);
                        }
                        else
                        {
                            _velocityEngine ??= new VelocityCycleEngine(
                                async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
                                () => _latestData.ActualVelocity,
                                _timings);
                            var stepCycle = 0;

                            do
                            {
                                stepCycle++;
                                Log($"步骤 {step.StepIndex}：速度循环第 {stepCycle} 次开始。");
                                _velocityEngine!.Start(
                                    stepVelocityRpm,
                                    (int)(stepForwardSeconds * 1000),
                                    (int)(stepReverseSeconds * 1000),
                                    stepStopMs,
                                    1,
                                    stepVelocityMotionMode,
                                    applyStopBeforeCompletion: true);
                                await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration,
                                    () => _velocityEngine is { IsRunning: false });
                            } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                        }
                        break;
                    }

                    case TestMode.Position:
                    {
                        var stepPositionA = step.PositionA ?? config.PositionA;
                        var stepPositionB = step.PositionB ?? config.PositionB;
                        var stepPositionWindow = step.PositionWindow ?? config.PositionWindow;
                        var stepProfileVelocity = step.ProfileVelocity ?? config.ProfileVelocity;
                        var stepAccelMs = step.AccelMs ?? config.AccelMs;
                        var stepDecelMs = step.DecelMs ?? config.DecelMs;

                        _positionEngine ??= new PositionCycleEngine(
                            async (pos, t) => await _motor.SetPositionAsync(pos, t),
                            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
                            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
                            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
                            () => _latestData.UserPosition,
                            () => _latestData.ActualVelocity,
                            _timings);
                        var stepCycle = 0;

                        do
                        {
                            stepCycle++;
                            Log($"步骤 {step.StepIndex}：位置循环第 {stepCycle} 次开始。");
                            _positionEngine!.Start(stepPositionA, stepPositionB, stepPositionWindow, 1,
                                stepProfileVelocity, stepAccelMs, stepDecelMs);
                            await WaitForLoadStepCycleCompleteAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration,
                                () => _positionEngine is { IsRunning: false });
                        } while (!ct.IsCancellationRequested && DateTime.Now - stepStart < stepDuration);
                        break;
                    }

                    case TestMode.Torque:
                        Log($"步骤 {step.StepIndex}：力矩保持运行。");
                        await WaitForLoadStepBoundaryAsync(ct, config, step.StepIndex, stepModeText, stepStart, stepDuration);
                        break;
                }

                if (ShouldRunStepEndPowerCycle())
                    await ExecuteStepEndPowerCycleRecordFlowAsync(config, step.StepIndex, stepMode, stepModeText, ct);

                CompletedLoops++;
                StateChanged?.Invoke();
                Log($"步骤 {step.StepIndex} 完成。");
            }

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            Log(cycleTarget == 0
                ? $"负载序列第 {currentCycle} 轮完成。"
                : $"负载序列第 {currentCycle}/{cycleTarget} 轮完成。");
        }
    }
    private async Task ConfigureLoadStepModeAsync(TestConfig config, LoadSequenceStep step, TestMode stepMode, CancellationToken ct)
    {
        await EnsureLoadStepModeAsync(stepMode, ct);

        switch (stepMode)
        {
            case TestMode.Velocity:
            {
                var accel = step.VelocityAccelMs ?? config.VelocityAccelMs;
                var decel = step.VelocityDecelMs ?? config.VelocityDecelMs;
                if (accel > 0)
                    await _motor.SetVelocityAccelAsync(accel, ct);
                if (decel > 0)
                    await _motor.SetVelocityDecelAsync(decel, ct);
                Log($"步骤 {step.StepIndex}：速度参数已应用，加速={accel}ms，减速={decel}ms。");
                break;
            }
            case TestMode.Position:
            {
                var vel = step.ProfileVelocity ?? config.ProfileVelocity;
                var accel = step.AccelMs ?? config.AccelMs;
                var decel = step.DecelMs ?? config.DecelMs;
                if (vel > 0)
                    await _motor.SetProfileVelocityAsync(vel, ct);
                if (accel > 0)
                    await _motor.SetProfileAccelAsync(accel, ct);
                if (decel > 0)
                    await _motor.SetProfileDecelAsync(decel, ct);
                Log($"步骤 {step.StepIndex}：位置参数已应用，速度={vel}rpm，加速={accel}ms，减速={decel}ms。");
                break;
            }
            case TestMode.Torque:
            {
                var target = step.MotorTargetTorque ?? config.TargetTorque;
                var maxSpeed = step.MotorTorqueMaxSpeed ?? config.TorqueMaxSpeed;
                var rampMs = step.MotorTorqueRampMs ?? config.TorqueRampMs;
                await _motor.SetTorqueMaxSpeedAsync(maxSpeed, ct);
                await _motor.SetTorqueRampAsync(rampMs, ct);
                await _motor.SetTorqueAsync(target, ct);
                Log($"步骤 {step.StepIndex}：力矩参数已应用，目标={target}，最大速度={maxSpeed}rpm，斜坡={rampMs}ms。");
                break;
            }
        }
    }

    private async Task EnsureLoadStepModeAsync(TestMode stepMode, CancellationToken ct)
    {
        if (_activeLoadStepMode is null)
        {
            Log($"负载序列初次设置模式：{stepMode}。");
            if (!await _motor.SetModeAsync(MapToCia402Mode(stepMode), ct))
                throw new InvalidOperationException($"负载序列模式设置失败：设置到 {stepMode} 失败。");
            _activeLoadStepMode = stepMode;
            Log($"模式设置完成：{stepMode}。");
            return;
        }

        if (_activeLoadStepMode == stepMode)
        {
            Log($"模式保持不变：{stepMode}。");
            return;
        }

        Log($"模式切换：{_activeLoadStepMode} -> {stepMode}，执行流程：停机 -> 下使能 -> 切换模式 -> 上使能。");
        if (!await _motor.StopAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：停机失败。");
        Log("模式切换流程：停机成功。");
        if (!await _motor.DisableAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：下使能失败。");
        Log("模式切换流程：下使能成功。");
        if (!await _motor.SetModeAsync(MapToCia402Mode(stepMode), ct))
            throw new InvalidOperationException($"负载序列模式切换失败：切换到 {stepMode} 失败。");
        Log($"模式切换流程：已切换到 {stepMode}。");
        if (!await _motor.EnableAsync(ct))
            throw new InvalidOperationException("负载序列模式切换失败：上使能失败。");
        Log("模式切换流程：上使能成功。");

        _velocityEngine?.Dispose();
        _velocityEngine = null;
        _positionEngine?.Dispose();
        _positionEngine = null;
        _activeLoadStepMode = stepMode;
        Log($"模式切换完成：当前模式={stepMode}。");
    }

    private static Cia402Mode MapToCia402Mode(TestMode mode)
        => mode switch
        {
            TestMode.Velocity => Cia402Mode.ProfileVelocity,
            TestMode.Position => Cia402Mode.ProfilePosition,
            TestMode.Torque => Cia402Mode.ProfileTorque,
            _ => Cia402Mode.ProfileVelocity,
        };

    private async Task WaitForLoadStepCycleCompleteAsync(
        CancellationToken ct,
        TestConfig config,
        int stepIndex,
        string phaseName,
        DateTime stepStart,
        TimeSpan stepDuration,
        Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - stepStart).TotalSeconds, stepDuration.TotalSeconds);
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(stepIndex, phaseName))
                break;

            await TryRecordTimedSampleAsync(config, stepIndex, phaseName, collectInterval, ct);

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private async Task WaitForLoadStepBoundaryAsync(
        CancellationToken ct,
        TestConfig config,
        int stepIndex,
        string phaseName,
        DateTime stepStart,
        TimeSpan stepDuration)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - stepStart).TotalSeconds, stepDuration.TotalSeconds);
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(stepIndex, phaseName))
                break;

            await TryRecordTimedSampleAsync(config, stepIndex, phaseName, collectInterval, ct);

            if (now - stepStart >= stepDuration)
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>閫熷害妯″紡锛氭鍙嶈浆寰幆锛屾瘡娆″惊鐜?= 涓€娆″畬鏁存鍙嶈浆鍛ㄦ湡</summary>
    private async Task RunVelocityModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;
        Log($"速度模式开始：方式={config.VelocityMotionMode}，目标转速={config.VelocityRpm}rpm，时长={FormatRunDuration(runDuration)}。");

        if (config.VelocityMotionMode == VelocityMotionMode.SingleDirection)
        {
            SetState(TestSequenceState.Running, runDuration.TotalSeconds);
            if (!await _motor.SetVelocityAsync(config.VelocityRpm, ct))
            {
                Log("速度模式下发单方向转速失败。");
                return;
            }
            Log($"单方向速度命令已下发：{config.VelocityRpm}rpm。");

            await WaitForCycleCompleteAsync(ct, 1, config.CollectionTimeS, config,
                "Velocity", modeStart, runDuration, () => DateTime.Now - modeStart >= runDuration);
            Log("速度模式（单方向）运行结束。");
            return;
        }

        _velocityEngine = new VelocityCycleEngine(
            async (rpm, t) => await _motor.SetVelocityAsync(rpm, t),
            () => _latestData.ActualVelocity,
            _timings);

        _velocityEngine.StatusChanged += status => Log($"[速度循环] {status}");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            Log($"速度模式循环第 {CompletedLoops + 1} 次开始。");
            _velocityEngine.Start(
                config.VelocityRpm,
                (int)(config.ForwardSeconds * 1000),
                (int)(config.ReverseSeconds * 1000),
                config.VelStopMs,
                1,
                config.VelocityMotionMode,
                applyStopBeforeCompletion: true);
            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Velocity", modeStart, runDuration, () => _velocityEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();
            Log($"速度模式循环第 {CompletedLoops} 次完成。");

            if (ShouldRunInterCyclePowerCycle())
                await ExecuteInterCyclePowerCycleAsync(config, CompletedLoops, "Velocity", ct);

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
        Log("速度模式运行结束。");
    }

    /// <summary>绛夊緟寰幆瀹屾垚锛堥€氱敤鏂规硶锛?/summary>
    private async Task WaitForCycleCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS,
        TestConfig config, string mode, DateTime modeStart, TimeSpan modeDuration, Func<bool> isCompleted)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));

        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - modeStart).TotalSeconds, modeDuration.TotalSeconds);
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(loop, mode))
                break;

            await TryRecordTimedSampleAsync(config, loop, mode, collectInterval, ct);

            if (isCompleted())
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunPositionModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;
        Log($"位置模式开始：A={config.PositionA}，B={config.PositionB}，窗口={config.PositionWindow}，时长={FormatRunDuration(runDuration)}。");

        _positionEngine = new PositionCycleEngine(
            async (pos, t) => await _motor.SetPositionAsync(pos, t),
            async (vel, t) => await _motor.SetProfileVelocityAsync(vel, t),
            async (acc, t) => await _motor.SetProfileAccelAsync(acc, t),
            async (dec, t) => await _motor.SetProfileDecelAsync(dec, t),
            () => _latestData.UserPosition,
            () => _latestData.ActualVelocity,
            _timings);

        _positionEngine.StatusChanged += status => Log($"[位置循环] {status}");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        while (!ct.IsCancellationRequested)
        {
            Log($"位置模式循环第 {CompletedLoops + 1} 次开始。");
            _positionEngine.Start(config.PositionA, config.PositionB, config.PositionWindow, 1,
                config.ProfileVelocity, config.AccelMs, config.DecelMs);

            await WaitForCycleCompleteAsync(ct, CompletedLoops + 1, config.CollectionTimeS, config,
                "Position", modeStart, runDuration, () => _positionEngine is { IsRunning: false });

            if (ct.IsCancellationRequested || _thresholdTriggered)
                break;

            CompletedLoops++;
            StateChanged?.Invoke();
            _recorder.Flush();
            Log($"位置模式循环第 {CompletedLoops} 次完成。");

            if (ShouldRunInterCyclePowerCycle())
                await ExecuteInterCyclePowerCycleAsync(config, CompletedLoops, "Position", ct);

            if (DateTime.Now - modeStart >= runDuration)
                break;
        }
        Log("位置模式运行结束。");
    }

    /// <summary>鍔涚煩妯″紡锛氭寔缁緭鍑鸿浆鐭╋紝鐩村埌鐢ㄦ埛鍋滄</summary>
    private async Task RunTorqueModeAsync(TestConfig config, CancellationToken ct)
    {
        var runDuration = ResolveRunDuration(config.RunDurationHours);
        var modeStart = DateTime.Now;
        Log($"力矩模式开始：目标={config.TargetTorque}，最大速度={config.TorqueMaxSpeed}rpm，斜坡={config.TorqueRampMs}ms，时长={FormatRunDuration(runDuration)}。");

        SetState(TestSequenceState.Running, runDuration.TotalSeconds);
        await _motor.SetTorqueAsync(config.TargetTorque, ct);
        Log("力矩命令已下发。");

        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, config.CollectionTimeS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            TotalElapsedS = (now - _runStartTime).TotalSeconds;
            PhaseElapsedS = Math.Min((now - modeStart).TotalSeconds, runDuration.TotalSeconds);
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(1, "Torque"))
                break;

            await TryRecordTimedSampleAsync(config, 1, "Torque", collectInterval, ct);

            if (now - modeStart >= runDuration)
                break;
            await timer.WaitForNextTickAsync(ct);
        }
        Log("力矩模式运行结束。");
    }

    private static TimeSpan ResolveRunDuration(double runDurationHours)
    {
        if (double.IsNaN(runDurationHours) || double.IsInfinity(runDurationHours))
            runDurationHours = 0.001;
        if (runDurationHours <= 0)
            return TimeSpan.MaxValue;
        return TimeSpan.FromHours(runDurationHours);
    }

    private static string FormatRunDuration(TimeSpan duration)
        => duration == TimeSpan.MaxValue
            ? "无限"
            : $"{duration.TotalHours:F3}h";

    private void NotifyThresholdExceeded(ThresholdViolation alarm)
    {
        try
        {
            ThresholdExceeded?.Invoke(alarm);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ThresholdExceeded handler failed: {ex}");
        }
    }

    private async Task WriteDynamometerStepWithRetryAsync(byte slaveId, ushort register, ushort value, CancellationToken ct)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                Log($"测功机写入尝试 {attempt}/{maxAttempts}：Slave={slaveId} Register=0x{register:X4} Value={value}");
                await _dynamometerWriteGate.RunAsync(
                    innerCt => _modbus!.WriteRegisterAsync(
                        slaveId,
                        register,
                        value,
                        ModbusPriority.High,
                        innerCt),
                    ct);
                Log("测功机写入成功。");
                return;
            }
            catch (Exception ex) when (IsTransientModbusWriteError(ex) && attempt < maxAttempts)
            {
                lastError = ex;
                Log($"测功机写入失败，准备重试：{ex.Message}");
                await Task.Delay(100 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                Log($"测功机写入失败，不再重试：{ex.Message}");
                break;
            }
        }

        throw new InvalidOperationException(
            $"测功机写入失败(已重试{maxAttempts - 1}次): {lastError?.Message ?? "未知错误"}",
            lastError);
    }

    private static bool IsTransientModbusWriteError(Exception ex)
        => ex is TimeoutException or IOException or InvalidDataException;

    private static HashSet<string> BuildRecordFieldSet(IEnumerable<string>? fields, bool defaultToAll)
    {
        var set = new HashSet<string>(
            (fields ?? []).Where(TestDataRecorder.AllFields.Contains),
            StringComparer.Ordinal);

        if (set.Count == 0 && defaultToAll)
            set.UnionWith(TestDataRecorder.AllFields);

        return set;
    }

    private async Task TryRecordTimedSampleAsync(
        TestConfig config,
        int loop,
        string phase,
        TimeSpan collectInterval,
        CancellationToken ct)
    {
        if (!_recorder.IsOpen || _suspendTimeSampling)
            return;
        if (_timeRecordFields.Count == 0)
            return;

        var nowUtc = DateTime.UtcNow;
        if (nowUtc - _lastCollectUtc < collectInterval)
            return;

        await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
        await PollPeripheralDataAsync(config, ct);
        WriteRecordRow(loop, phase, "", TestRecordModes.Time, "", _timeRecordFields);
        _lastCollectUtc = nowUtc;
    }

    private void WriteRecordRow(
        int loop,
        string phase,
        string remark,
        string recordMode,
        string recordTag,
        IReadOnlySet<string>? enabledFields)
    {
        _recorder.Record(loop, phase, _latestData, TotalElapsedS,
            _currentLoadStep, _currentLoadDesc,
            _latestModbusValues, _latestSensorTelemetry,
            _currentSequenceTorqueSetting, _latestSensorTelemetry?.Torque,
            remark, recordMode, recordTag, enabledFields);
    }

    private bool ShouldRunStepEndPowerCycle()
        => _recorder.IsOpen
           && _powerCycleRecordFields.Count > 0;

    private bool ShouldRunInterCyclePowerCycle()
        => _recorder.IsOpen
           && _powerCycleRecordFields.Count > 0;

    /// <summary>循环间上下电流程：电机零速 → 下使能 → 下电采样 → 断/上电 → 恢复 → 上电采样</summary>
    private async Task ExecuteInterCyclePowerCycleAsync(
        TestConfig config,
        int cycleNum,
        string phaseName,
        CancellationToken ct)
    {
        if (!config.RelayEnabled)
        {
            Log($"循环 {cycleNum}：已启用上下电记录，但继电器未启用，跳过上下电流程。");
            return;
        }
        if (_modbus is null)
        {
            Log($"循环 {cycleNum}：上下电流程跳过，Modbus 未连接。");
            return;
        }

        Log($"循环 {cycleNum}：执行上下电流程。");

        // 1. 电机零速
        await _motor.SetVelocityAsync(0, ct);
        await Task.Delay(200, ct);

        // 2. 下使能
        await _motor.DisableAsync(ct);

        _suspendTimeSampling = true;
        try
        {
            // 3. 下电前采样
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
            await PollPeripheralDataAsync(config, ct);
            WriteRecordRow(cycleNum, phaseName, "", TestRecordModes.PowerCycleBefore, "下电", _powerCycleRecordFields);

            // 4. 继电器断/上电 + 恢复
            using (var writePriorityScope = _enterModbusWritePriorityScope?.Invoke())
            {
                Log($"循环 {cycleNum}：断电前快照完成，开始继电器操作。");
                await ExecuteRelayPowerCycleAndRecoverAsync(config, config.Mode, cycleNum, ct);
            }

            // 5. 上电后采样
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
            await PollPeripheralDataAsync(config, ct);
            WriteRecordRow(cycleNum, phaseName, "", TestRecordModes.PowerCycleAfter, "上电", _powerCycleRecordFields);

            _recorder.Flush();
            Log($"循环 {cycleNum}：上下电流程完成。");
        }
        finally
        {
            _suspendTimeSampling = false;
            _lastCollectUtc = DateTime.UtcNow;
        }
    }

    private async Task ExecuteStepEndPowerCycleRecordFlowAsync(
        TestConfig config,
        int stepIndex,
        TestMode stepMode,
        string phaseName,
        CancellationToken ct)
    {
        if (!config.RelayEnabled)
        {
            Log($"步骤 {stepIndex}：已启用步骤末上下电记录，但继电器未启用，跳过。");
            return;
        }

        if (_modbus is null)
            throw new InvalidOperationException("步骤末上下电记录流程失败：Modbus 未连接。");
        if (_router is null || _canBus is null)
            throw new InvalidOperationException("步骤末上下电记录流程失败：CAN 通道未就绪。");

        _suspendTimeSampling = true;
        try
        {
            Log($"步骤 {stepIndex}：开始步骤末上下电记录流程。");

            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
            await PollPeripheralDataAsync(config, ct);
            WriteRecordRow(stepIndex, phaseName, "", TestRecordModes.PowerCycleBefore, "继电器操作前", _powerCycleRecordFields);

            using (var writePriorityScope = _enterModbusWritePriorityScope?.Invoke())
            {
                Log($"步骤 {stepIndex}：断电前快照完成，已暂停扭矩轮询。");
                await ExecuteRelayPowerCycleAndRecoverAsync(config, stepMode, stepIndex, ct);
            }

            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: true, ct);
            await PollPeripheralDataAsync(config, ct);
            WriteRecordRow(stepIndex, phaseName, "", TestRecordModes.PowerCycleAfter, "继电器操作后", _powerCycleRecordFields);

            _recorder.Flush();
            Log($"步骤 {stepIndex}：步骤末上下电记录流程完成。");
        }
        finally
        {
            _suspendTimeSampling = false;
            _lastCollectUtc = DateTime.UtcNow;
        }
    }

    private async Task ExecuteRelayPowerCycleAndRecoverAsync(
        TestConfig config,
        TestMode stepMode,
        int stepIndex,
        CancellationToken ct)
    {
        var relayConfig = config.RelayModule.Normalize();
        if (_modbus is null)
            throw new InvalidOperationException("继电器流程失败：Modbus 未连接。");

        Log($"步骤 {stepIndex}：执行继电器断电。");
        await _relayExecutor.WriteOffAsync(_modbus, relayConfig, ModbusPriority.High, ct);
        await Task.Delay(relayConfig.OffDelayMs, ct);
        Log($"步骤 {stepIndex}：执行继电器上电。");
        await _relayExecutor.WriteOnAsync(_modbus, relayConfig, ModbusPriority.High, ct);

        var maxAttempts = Math.Max(1, config.PowerRecoverRetryCount);
        Exception? lastError = null;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                Log($"步骤 {stepIndex}：执行激活+使能恢复（尝试 {attempt}/{maxAttempts}）。");
                await WaitWithTimeoutAsync(
                    token => WaitHeartbeatAndActivateIfNeededAsync(config.NodeId, token),
                    TimeSpan.FromSeconds(30),
                    "等待上电后心跳",
                    ct);

                if (!await _motor.EnableAsync(ct))
                    throw new InvalidOperationException("使能失败。");

                await WaitWithTimeoutAsync(
                    token => WaitMotorStateAsync(config.NodeId, Cia402State.OperationEnabled, token),
                    TimeSpan.FromSeconds(30),
                    "等待使能确认",
                    ct);

                if (!await _motor.SetModeAsync(MapToCia402Mode(stepMode), ct))
                    Log($"步骤 {stepIndex}：恢复后模式设置失败({stepMode})，将在后续步骤重设。");

                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                lastError = ex;
                Log($"步骤 {stepIndex}：恢复失败，准备重试：{ex.Message}");
                await Task.Delay(200 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        throw new InvalidOperationException(
            $"步骤 {stepIndex}：上下电后恢复失败(已重试{maxAttempts - 1}次): {lastError?.Message ?? "未知错误"}",
            lastError);
    }

    private async Task WaitHeartbeatAndActivateIfNeededAsync(byte nodeId, CancellationToken ct)
    {
        var heartbeat = await WaitHeartbeatAsync(nodeId, ct);
        if (!IsAllZero(heartbeat))
            return;

        if (_canBus is null)
            throw new InvalidOperationException("无法发送激活帧：CAN 总线未初始化。");

        Log("检测到心跳全 0，发送激活帧 0x10 0x10。");
        _canBus.Send(new CanFrame(nodeId, [0x10, 0x10]));
        await Task.Delay(200, ct);
        await WaitHeartbeat7FAsync(nodeId, ct);
    }

    private async Task<byte[]> WaitHeartbeatAsync(byte nodeId, CancellationToken ct)
    {
        if (_router is null)
            throw new InvalidOperationException("无法订阅心跳：CAN 路由未初始化。");

        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint cobId = (uint)(0x700 + nodeId);
        IDisposable? sub = null;
        try
        {
            sub = _router.Subscribe(cobId, frame =>
            {
                if (frame.DataLength > 0)
                    tcs.TrySetResult(frame.ToArray());
            });

            using var _ = ct.Register(() => tcs.TrySetCanceled(ct));
            return await tcs.Task;
        }
        finally
        {
            sub?.Dispose();
        }
    }

    private async Task WaitHeartbeat7FAsync(byte nodeId, CancellationToken ct)
    {
        if (_router is null)
            throw new InvalidOperationException("无法订阅心跳：CAN 路由未初始化。");

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        uint cobId = (uint)(0x700 + nodeId);
        IDisposable? sub = null;
        try
        {
            sub = _router.Subscribe(cobId, frame =>
            {
                if (frame.DataLength > 0 && frame.GetByte(0) == 0x7F)
                    tcs.TrySetResult();
            });

            using var _ = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task;
        }
        finally
        {
            sub?.Dispose();
        }
    }

    private static bool IsAllZero(byte[] data)
    {
        foreach (var b in data)
            if (b != 0) return false;
        return true;
    }

    private async Task WaitMotorStateAsync(byte nodeId, Cia402State target, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await RefreshMotorTelemetryAsync(nodeId, includeSlowFields: false, ct);
            if (_latestData.State == target)
                return;
            await Task.Delay(50, ct);
        }
    }

    private static async Task WaitWithTimeoutAsync(
        Func<CancellationToken, Task> action,
        TimeSpan timeout,
        string stepName,
        CancellationToken externalToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        cts.CancelAfter(timeout);
        try
        {
            await action(cts.Token);
        }
        catch (OperationCanceledException) when (!externalToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            throw new TimeoutException($"{stepName} 超时({timeout.TotalSeconds:F0}s)。");
        }
    }


    /// <summary>绛夊緟浣嶇疆杩愬姩瀹屾垚</summary>
    private async Task WaitForPositionCompleteAsync(CancellationToken ct, int loop, int collectionIntervalS, TestConfig config)
    {
        var collectInterval = TimeSpan.FromSeconds(Math.Max(1, collectionIntervalS));
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_timings.TestSequencePollingMs));
        while (!ct.IsCancellationRequested)
        {
            TotalElapsedS = (DateTime.Now - _runStartTime).TotalSeconds;
            PhaseElapsedS = TotalElapsedS;
            StateChanged?.Invoke();
            await RefreshMotorTelemetryAsync(config.NodeId, includeSlowFields: false, ct);

            if (CheckThresholds(loop, "Position"))
                break;

            await TryRecordTimedSampleAsync(config, loop, "Position", collectInterval, ct);

            if (_positionEngine is { IsRunning: false })
                break;

            await timer.WaitForNextTickAsync(ct);
        }
    }

    private Task PollPeripheralDataAsync(TestConfig config, CancellationToken _)
    {
        if (!config.ModbusEnabled || _modbus is null)
        {
            _latestModbusValues = null;
            _latestSensorTelemetry = null;
            return Task.CompletedTask;
        }

        if (config.SensorEnabled)
        {
            if (_torqueTelemetryCache is not null
                && _torqueTelemetryCache.TryGetLatest(config.SensorSlaveId, out var cachedReading, out var ts))
            {
                _latestSensorTelemetry = cachedReading;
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

        _latestModbusValues = null;
        return Task.CompletedTask;
    }

    private Task RefreshMotorTelemetryAsync(byte nodeId, bool includeSlowFields, CancellationToken ct)
    {
        if (nodeId == 0 || !_sdoSnapshotStore.TryGetLatest(nodeId, out var snapshot))
            return Task.CompletedTask;

        var source = snapshot.MotorData;

        var next = _latestData with
        {
            ActualVelocity = source.ActualVelocity,
            AbsolutePosition = source.AbsolutePosition,
            ActualTorque = source.ActualTorque,
            ActualCurrent = source.ActualCurrent,
            BusVoltage = source.BusVoltage,
            AlarmCode = source.AlarmCode,
            Encoder2Position = source.Encoder2Position,
            StatusWord = source.StatusWord,
            State = source.State,
            UserPosition = source.UserPosition,
        };

        if (includeSlowFields)
        {
            next = next with
            {
                CoilTemperature = source.CoilTemperature,
                ModuleTemperature = source.ModuleTemperature,
                ActualMode = source.ActualMode
            };
        }

        if (_recordInternalEncoder)
            next = next with { InternalEncoder = source.InternalEncoder };

        _latestData = next with { Timestamp = DateTime.Now };
        return Task.CompletedTask;
    }

    private bool CheckThresholds(int loop, string phase)
    {
        if (_thresholdTriggered)
            return true;

        var alarmCode = _latestData.AlarmCode;
        var statusWord = _latestData.StatusWord;

        // 双重报警检测：
        // 1. CIA402 故障状态（StatusWord bit 3）→ 立即触发
        // 2. 报警码变化（AlarmCode != 0 且不同于上次已触发值）→ 立即触发
        const ushort faultMask = 0x0008;
        if ((statusWord & faultMask) != 0 ||
            (alarmCode != 0 && alarmCode != _lastAlarmCode))
        {
            _lastAlarmCode = alarmCode;
            var alarmDesc = AlarmDecoder.GetDescription(alarmCode);
            var displayName = string.IsNullOrEmpty(alarmDesc) ? "报警码" : $"报警码({alarmDesc})";
            TriggerAlarm(new ThresholdViolation("AlarmCode", displayName,
                alarmCode, 0, ThresholdDirection.Above), loop, phase);
            return true;
        }

        // 更新已追踪报警码（报警码归零时同步重置）
        if (alarmCode == 0 && _lastAlarmCode != 0)
            _lastAlarmCode = 0;

        var alarm = _thresholdDetector.Detect(_latestData, _thresholdSettings);
        if (alarm is null)
            return false;

        TriggerAlarm(alarm, loop, phase);
        return true;
    }

    private void TriggerAlarm(ThresholdViolation alarm, int loop, string phase)
    {
        if (_thresholdTriggered)
            return;

        _thresholdTriggered = true;
        HasThresholdAlarm = true;
        LastAlarm = alarm;

        if (_recorder.IsOpen)
        {
            WriteRecordRow(loop, phase, alarm.Remark, TestRecordModes.Time, "", _timeRecordFields);
            _recorder.Flush();
        }

        Log($"阈值触发：{alarm.Message}");
        _cts?.Cancel();
    }

    private void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        LogMessage?.Invoke($"{DateTime.Now:HH:mm:ss.fff}  {message}");
    }

    private static bool TryMapDynamometerStep(
        IReadOnlyList<DynamometerTorquePoint> table,
        double targetTorqueNm,
        out ushort stepValue,
        out double mappedTorqueNm)
    {
        stepValue = 0;
        mappedTorqueNm = 0;
        if (table.Count == 0 || double.IsNaN(targetTorqueNm) || double.IsInfinity(targetTorqueNm))
            return false;

        var minTorqueNm = table.Min(p => p.TorqueNm);
        var maxTorqueNm = table.Max(p => p.TorqueNm);
        double lowerToleranceNm = 0;
        double upperToleranceNm = 0;
        if (table.Count >= 2)
        {
            var ordered = table.OrderBy(p => p.Step).ToList();
            var firstSpan = Math.Abs(ordered[1].TorqueNm - ordered[0].TorqueNm);
            var lastSpan = Math.Abs(ordered[^1].TorqueNm - ordered[^2].TorqueNm);
            lowerToleranceNm = firstSpan / 2.0;
            upperToleranceNm = lastSpan / 2.0;
        }

        if (targetTorqueNm < minTorqueNm - lowerToleranceNm || targetTorqueNm > maxTorqueNm + upperToleranceNm)
            return false;

        var nearest = table
            .OrderBy(p => Math.Abs(p.TorqueNm - targetTorqueNm))
            .ThenBy(p => p.Step)
            .First();

        stepValue = nearest.Step;
        mappedTorqueNm = nearest.TorqueNm;
        return true;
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
        _telemetryLease?.Dispose();
        _telemetryLease = null;
        _velocityEngine?.Dispose();
        _positionEngine?.Dispose();
        _recorder.Dispose();
    }
}
