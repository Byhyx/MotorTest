using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Settings;
using MotorTester.Core.TestSequence;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class ModbusViewModel : ObservableObject, IDisposable
{
    private const int MaxOperationLogLines = 300;
    private const int DynamometerMinIntervalMs = 100;
    private const int CalibrationSettleDelayDefaultMs = 200;
    private const int CalibrationSettleDelayMinMs = 0;
    private const int CalibrationSensorSampleGapMs = 200;
    private const int CalibrationSensorReadTimeoutMs = 3000;
    private const int CalibrationSampleMaxAttempts = 3;
    private const int CalibrationReadbackMaxAttempts = 3;

    private readonly IModbusClient _modbus;
    private readonly ITorqueSensorReader _torqueSensorReader;
    private readonly IUiDispatcher _dispatcher;
    private NodeModbusStore? _store;
    private readonly RequestIntervalGate _dynamometerRequestGate = new(TimeSpan.FromMilliseconds(DynamometerMinIntervalMs));
    private readonly RelayModuleExecutor _relayExecutor = new();
    private readonly Queue<string> _operationLogLines = new();
    private DynamometerTorqueTable? _dynamometerTorqueTable;
    private bool _syncingCombinedEnable;
    private bool _suppressRelaySettingsSave;
    private bool _suppressDynamometerSettingsSave;
    private bool _suppressExternalSettingsSave;
    private bool _isReloadingSettings;
    private int _calibrationSessionSeed;
    private CancellationTokenSource? _calibrationCts;

    [ObservableProperty] private bool _isModbusEnabled;
    [ObservableProperty] private bool _isDynamometerEnabled;
    [ObservableProperty] private bool _isTorqueSensorEnabled;
    [ObservableProperty] private bool _isRelayEnabled;
    [ObservableProperty] private byte _slaveId = 2;
    [ObservableProperty] private byte _dynamometerSlaveId = 2;
    [ObservableProperty] private byte _sensorSlaveId = 1;
    [ObservableProperty] private ushort _dynamometerTorqueRegister = TorqueSensorRegisterParser.DefaultTorqueSetRegister;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = "未连接";
    [ObservableProperty] private bool _isTestRunning;

    [ObservableProperty] private string _readAddress = "";
    [ObservableProperty] private string _readCount = "";
    [ObservableProperty] private string _readResult = "";
    [ObservableProperty] private bool _isRecordingOperationLog;
    [ObservableProperty] private string _operationLogFilePath = "";
    private LogFileRecorder? _logRecorder;
    private byte _nodeId;

    partial void OnIsRecordingOperationLogChanged(bool value)
    {
        if (value)
        {
            if (_logRecorder is not null)
                return;
            _logRecorder = new LogFileRecorder("Modbus操作日志", _nodeId, DateTime.Now);
            _logRecorder.FileChanged += OnOperationLogFileChanged;
            _logRecorder.SetBaseline(ReadResult);
            OnOperationLogFileChanged(_logRecorder.Start());
        }
        else
        {
            StopLogRecorder();
        }
    }

    partial void OnReadResultChanged(string value) => _logRecorder?.WriteDelta(value);

    private void OnOperationLogFileChanged(string path) => OperationLogFilePath = path;

    private void StopLogRecorder()
    {
        if (_logRecorder is null)
            return;
        _logRecorder.FileChanged -= OnOperationLogFileChanged;
        _logRecorder.Dispose();
        _logRecorder = null;
        OperationLogFilePath = string.Empty;
    }
    [ObservableProperty] private string _writeAddress = "";
    [ObservableProperty] private string _writeValue = "";
    [ObservableProperty] private int _manualTorqueValue;

    [ObservableProperty] private string _loadSequencePath = "";
    [ObservableProperty] private string _loadSequenceStatus = "未加载";
    [ObservableProperty] private byte _relaySlaveId = 1;
    [ObservableProperty] private ushort _relayStartRegister;
    [ObservableProperty] private ushort _relayQuantity = 1;
    [ObservableProperty] private ushort _relayOffValue;
    [ObservableProperty] private ushort _relayOnValue = 1;
    [ObservableProperty] private int _relayOffDelayMs = 5000;
    [ObservableProperty] private int _dynamometerMaxStep = 255;
    [ObservableProperty] private double _dynamometerRangeMaxNm = 50;
    [ObservableProperty] private int _calibrationSettleDelayMs = CalibrationSettleDelayDefaultMs;
    [ObservableProperty] private double _dynamometerTargetTorqueNm;
    [ObservableProperty] private string _dynamometerRangeTablePath = "";
    [ObservableProperty] private string _dynamometerRangeTableStatus = "未加载量程表";
    [ObservableProperty] private bool _isCalibratingDynamometer;
    [ObservableProperty] private string _calibrationProgressText = "";

    public ObservableCollection<LoadSequenceStep> LoadSteps { get; } = [];
    public bool IsDynamometerControlEditable => IsConnected && IsDynamometerEnabled && !IsTestRunning;
    public bool IsSensorReadable => IsConnected && IsTorqueSensorEnabled;
    public bool IsRelayConfigEditable => !IsTestRunning;
    public bool IsRelayControlEditable => IsConnected && IsRelayEnabled && !IsTestRunning;
    public bool HasDynamometerRangeTable => _dynamometerTorqueTable is not null;

    public ushort SensorStartRegister => TorqueSensorRegisterParser.DefaultStartAddress;
    public ushort SensorRegisterCount => TorqueSensorRegisterParser.DefaultRegisterCount;
    public TorqueSensorRealtimeMonitor SensorMonitor { get; }
    public event Action<DynamometerCalibrationSessionStarted>? DynamometerCalibrationStarted;
    public event Action<DynamometerCalibrationStepSample>? DynamometerCalibrationStepCaptured;
    public event Action<DynamometerCalibrationSessionCompleted>? DynamometerCalibrationCompleted;

    public ModbusViewModel(
        IModbusClient modbus,
        ITorqueSensorReader torqueSensorReader,
        IUiDispatcher dispatcher,
        TorqueSensorRealtimeMonitor sensorMonitor)
    {
        _modbus = modbus;
        _torqueSensorReader = torqueSensorReader;
        _dispatcher = dispatcher;
        SensorMonitor = sensorMonitor;

        _modbus.StatusChanged += OnStatusChanged;
        ApplyConnectionStatus(_modbus.Status);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    public void SetNodeId(byte nodeId, PeripheralSettings fallback)
    {
        _nodeId = nodeId;
        _store = new NodeModbusStore(nodeId, fallback);
        ReloadFromSettings();
    }

    public void ReloadFromSettings()
    {
        _isReloadingSettings = true;
        try
        {
            LoadExternalSettings();
            LoadRelaySettings();
            LoadDynamometerSettings();

            SlaveId = DynamometerSlaveId;
            ReadAddress = $"0x{SensorStartRegister:X4}";
            ReadCount = SensorRegisterCount.ToString();
            WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
            WriteValue = "0";
            ManualTorqueValue = 0;

            _syncingCombinedEnable = true;
            IsModbusEnabled = IsDynamometerEnabled || IsTorqueSensorEnabled || IsRelayEnabled;
            _syncingCombinedEnable = false;

            SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, SensorSlaveId);
            SensorMonitor.SetExternalPause(false);
        }
        finally
        {
            _isReloadingSettings = false;
        }

        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    [RelayCommand(CanExecute = nameof(CanReadWrite))]
    private async Task ReadRegistersAsync()
    {
        try
        {
            var addr = ParseUshort(ReadAddress);
            var count = ushort.Parse(ReadCount);
            var vals = await _modbus.ReadHoldingRegistersAsync(SlaveId, addr, count);
            AppendOperationResult(string.Join("  ", vals.Select((v, i) => $"[0x{(addr + i):X4}] {v} (0x{v:X4})")));
        }
        catch (Exception ex)
        {
            AppendOperationResult($"错误: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanReadWrite))]
    private async Task WriteRegisterAsync()
    {
        try
        {
            var addr = ParseUshort(WriteAddress);
            var value = ParseUshort(WriteValue);
            await _modbus.WriteRegisterAsync(SlaveId, addr, value);
            AppendOperationResult($"写入成功: [0x{addr:X4}] = {value}");
        }
        catch (Exception ex)
        {
            AppendOperationResult($"错误: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanWriteDynamometerTorque))]
    private async Task WriteDynamometerTorqueAsync()
    {
        var torque = (ushort)Math.Clamp(ManualTorqueValue, 0, DynamometerMaxStep);
        ManualTorqueValue = torque;
        try
        {
            await WriteDynamometerStepWithRetryAsync(torque, $"阶数={torque}", CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppendOperationResult(ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanWriteDynamometerTorqueByTarget))]
    private async Task WriteDynamometerTorqueByTargetAsync()
    {
        if (_dynamometerTorqueTable is null)
        {
            AppendOperationResult("未加载量程表，无法按目标扭矩查表。");
            return;
        }

        if (!TryResolveDynamometerStep(DynamometerTargetTorqueNm, out var stepValue, out var mappedTorqueNm))
        {
            var (minTorqueNm, maxTorqueNm) = _dynamometerTorqueTable.GetTorqueRange();
            AppendOperationResult($"当前设置值超量程: 目标扭矩={DynamometerTargetTorqueNm:F3}Nm, 量程表范围={minTorqueNm:F3}~{maxTorqueNm:F3}Nm");
            return;
        }

        try
        {
            await WriteDynamometerStepWithRetryAsync(
                stepValue,
                $"目标扭矩={DynamometerTargetTorqueNm:F3}Nm -> 阶数={stepValue} (表值={mappedTorqueNm:F3}Nm)",
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppendOperationResult(ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCalibrateDynamometerRangeTable))]
    private async Task CalibrateDynamometerRangeTableAsync()
    {
        if (DynamometerRangeMaxNm <= 0)
        {
            AppendOperationResult("量程上限必须大于 0。");
            return;
        }

        int settleDelayMs = Math.Max(CalibrationSettleDelayMinMs, CalibrationSettleDelayMs);
        if (settleDelayMs != CalibrationSettleDelayMs)
            CalibrationSettleDelayMs = settleDelayMs;
        const int sampleCount = 3;
        const int sampleGapMs = CalibrationSensorSampleGapMs;
        int maxStep = Math.Clamp(DynamometerMaxStep, 1, 255);
        if (maxStep != DynamometerMaxStep)
            DynamometerMaxStep = maxStep;

        int sessionId = Interlocked.Increment(ref _calibrationSessionSeed);
        PublishCalibrationStarted(new DynamometerCalibrationSessionStarted(
            sessionId,
            DateTime.Now,
            maxStep,
            sampleCount,
            sampleGapMs,
            settleDelayMs));

        IsCalibratingDynamometer = true;
        CalibrationProgressText = "开始校准...";
        RefreshCommandStates();
        using var globalSensorMonitorPause = TorqueSensorRealtimeMonitor.PauseAllPolling();
        using var calibrationCts = new CancellationTokenSource();
        _calibrationCts = calibrationCts;
        var calibrationCt = calibrationCts.Token;

        try
        {
            var points = new List<DynamometerTorquePoint>(maxStep + 1);
            var reachedRangeMax = false;
            var stopStep = -1;
            var stopTorqueNm = double.NaN;
            for (var step = 0; step <= maxStep; step++)
            {
                calibrationCt.ThrowIfCancellationRequested();
                var writeValue = (ushort)step;
                ushort? readbackValue = null;
                try
                {
                    await WriteDynamometerStepWithRetryAsync(writeValue, $"校准写入阶数={step}", calibrationCt);
                    await Task.Delay(settleDelayMs, calibrationCt);
                    readbackValue = await TryReadDynamometerStepValueAsync(calibrationCt);

                    var stats = await SampleTorqueStatsWithRetryAsync(sampleCount, sampleGapMs, calibrationCt);
                    points.Add(new DynamometerTorquePoint((byte)step, stats.AverageNm));
                    PublishCalibrationStepCaptured(new DynamometerCalibrationStepSample(
                        sessionId,
                        step,
                        writeValue,
                        readbackValue,
                        stats.AverageNm,
                        stats.MinNm,
                        stats.MaxNm,
                        stats.Count,
                        DateTime.Now,
                        null));

                    CalibrationProgressText = $"校准进度: {step}/{maxStep}";
                    if (step % 16 == 0 || step == maxStep)
                        AppendOperationResult($"校准进度 {step}/{maxStep}, 扭矩={stats.AverageNm:F3}Nm");

                    if (stats.AverageNm >= DynamometerRangeMaxNm)
                    {
                        reachedRangeMax = true;
                        stopStep = step;
                        stopTorqueNm = stats.AverageNm;
                        CalibrationProgressText = $"校准进度: {step}/{maxStep}（已达到量程上限，准备结束）";
                        AppendOperationResult(
                            $"达到量程上限，提前结束校准: step={step}, 扭矩={stats.AverageNm:F3}Nm, 上限={DynamometerRangeMaxNm:F3}Nm");
                        break;
                    }
                }
                catch (OperationCanceledException) when (calibrationCt.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PublishCalibrationStepCaptured(new DynamometerCalibrationStepSample(
                        sessionId,
                        step,
                        writeValue,
                        readbackValue,
                        double.NaN,
                        double.NaN,
                        double.NaN,
                        0,
                        DateTime.Now,
                        ex.Message));
                    throw;
                }
            }

            await WriteDynamometerStepWithRetryAsync(0, "校准结束复位到阶数=0", calibrationCt);

            var table = new DynamometerTorqueTable(DynamometerRangeMaxNm, points);
            var outputPath = BuildRangeTablePath(DynamometerRangeMaxNm);
            DynamometerTorqueTableCsv.Save(outputPath, table);
            ApplyDynamometerRangeTable(table, outputPath);

            var completionMessage = reachedRangeMax
                ? $"校准完成（达到量程上限提前结束），共 {points.Count} 个阶点。停止阶数={stopStep}，扭矩={stopTorqueNm:F3}Nm。"
                : $"校准完成，共 {points.Count} 个阶点。";
            CalibrationProgressText = "校准完成";
            AppendOperationResult($"量程表已生成: {outputPath}");
            PublishCalibrationCompleted(new DynamometerCalibrationSessionCompleted(
                sessionId,
                true,
                completionMessage,
                DateTime.Now));
        }
        catch (OperationCanceledException) when (calibrationCt.IsCancellationRequested)
        {
            CalibrationProgressText = "校准已取消";
            AppendOperationResult("量程校准已取消。");
            PublishCalibrationCompleted(new DynamometerCalibrationSessionCompleted(
                sessionId,
                false,
                "校准已取消",
                DateTime.Now));
        }
        catch (Exception ex)
        {
            CalibrationProgressText = "校准失败";
            AppendOperationResult($"量程校准失败: {ex.Message}");
            PublishCalibrationCompleted(new DynamometerCalibrationSessionCompleted(
                sessionId,
                false,
                $"校准失败: {ex.Message}",
                DateTime.Now));
        }
        finally
        {
            if (ReferenceEquals(_calibrationCts, calibrationCts))
                _calibrationCts = null;
            IsCalibratingDynamometer = false;
            RefreshCommandStates();
        }
    }

    public void CancelDynamometerCalibration()
    {
        try
        {
            _calibrationCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race.
        }
    }

    [RelayCommand(CanExecute = nameof(CanRelayControl))]
    private async Task WriteRelayOffAsync()
    {
        var relay = BuildRelayModuleConfig();
        try
        {
            await _relayExecutor.WriteOffAsync(_modbus, relay, ModbusPriority.High, CancellationToken.None);
            AppendOperationResult($"继电器关闭成功: slave={relay.SlaveId}, start=0x{relay.StartRegister:X4}, quantity={relay.Quantity}, value={relay.OffValue}");
        }
        catch (Exception ex)
        {
            AppendOperationResult($"继电器关闭失败: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRelayControl))]
    private async Task WriteRelayOnAsync()
    {
        var relay = BuildRelayModuleConfig();
        try
        {
            await _relayExecutor.WriteOnAsync(_modbus, relay, ModbusPriority.High, CancellationToken.None);
            AppendOperationResult($"继电器打开成功: slave={relay.SlaveId}, start=0x{relay.StartRegister:X4}, quantity={relay.Quantity}, value={relay.OnValue}");
        }
        catch (Exception ex)
        {
            AppendOperationResult($"继电器打开失败: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanRelayControl))]
    private async Task ExecuteRelayPowerCycleAsync()
    {
        var relay = BuildRelayModuleConfig();
        try
        {
            await _relayExecutor.ExecutePowerCycleAsync(_modbus, relay, ModbusPriority.High, CancellationToken.None);
            AppendOperationResult($"继电器流程执行成功: 关闭 -> 延时({relay.OffDelayMs}ms) -> 打开");
        }
        catch (Exception ex)
        {
            AppendOperationResult($"继电器流程执行失败: {ex.Message}");
        }
    }

    [RelayCommand]
    private void LoadDynamometerRangeTable(string path)
    {
        try
        {
            var table = DynamometerTorqueTableCsv.Load(path, DynamometerRangeMaxNm);
            ApplyDynamometerRangeTable(table, path);
            AppendOperationResult($"量程表加载成功: {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            DynamometerRangeTableStatus = $"量程表加载失败: {ex.Message}";
            AppendOperationResult(DynamometerRangeTableStatus);
            RefreshCommandStates();
        }
    }

    public bool TryResolveDynamometerStep(double targetTorqueNm, out ushort stepValue, out double mappedTorqueNm)
    {
        stepValue = 0;
        mappedTorqueNm = 0;
        if (_dynamometerTorqueTable is null)
            return false;

        if (!_dynamometerTorqueTable.TryMapTargetTorque(targetTorqueNm, out var step, out mappedTorqueNm))
            return false;

        stepValue = step;
        return true;
    }

    public List<DynamometerTorquePoint> GetDynamometerTorqueTable()
        => _dynamometerTorqueTable?.Points.ToList() ?? [];

    public RelayModuleConfig BuildRelayModuleConfig()
        => new RelayModuleConfig
        {
            SlaveId = RelaySlaveId,
            StartRegister = RelayStartRegister,
            Quantity = RelayQuantity,
            OffValue = RelayOffValue,
            OnValue = RelayOnValue,
            OffDelayMs = RelayOffDelayMs
        }.Normalize();

    public IDisposable EnterWritePriorityScope()
        => TorqueSensorRealtimeMonitor.PauseAllPolling();

    private NodeModbusSettings BuildSettings()
    {
        return new NodeModbusSettings
        {
            DynamometerEnabled = IsDynamometerEnabled,
            SensorEnabled = IsTorqueSensorEnabled,
            RelayEnabled = IsRelayEnabled,
            DynamometerSlaveId = DynamometerSlaveId == 0 ? (byte)2 : DynamometerSlaveId,
            SensorSlaveId = SensorSlaveId == 0 ? (byte)1 : SensorSlaveId,
            DynamometerTorqueRegister = DynamometerTorqueRegister == 0
                ? TorqueSensorRegisterParser.DefaultTorqueSetRegister
                : DynamometerTorqueRegister,
            RelaySlaveId = RelaySlaveId == 0 ? (byte)1 : RelaySlaveId,
            RelayStartRegister = RelayStartRegister,
            RelayQuantity = RelayQuantity == 0 ? (ushort)1 : RelayQuantity,
            RelayOffValue = RelayOffValue,
            RelayOnValue = RelayOnValue,
            RelayOffDelayMs = Math.Max(0, RelayOffDelayMs),
            DynamometerMaxStep = Math.Clamp(DynamometerMaxStep, 1, 255),
            DynamometerRangeMaxNm = DynamometerRangeMaxNm > 0 ? DynamometerRangeMaxNm : 50,
            CalibrationSettleDelayMs = Math.Max(CalibrationSettleDelayMinMs, CalibrationSettleDelayMs),
            DynamometerTargetTorqueNm = Math.Max(0, DynamometerTargetTorqueNm),
            DynamometerRangeTablePath = DynamometerRangeTablePath ?? string.Empty,
            LoadSequencePath = LoadSequencePath ?? string.Empty,
        };
    }

    private void Save()
    {
        if (_store is null) return;
        _store.Save(BuildSettings());
    }

    private void LoadExternalSettings()
    {
        if (_store is null) return;
        _suppressExternalSettingsSave = true;
        try
        {
            var cfg = _store.Load();
            IsDynamometerEnabled = cfg.DynamometerEnabled;
            IsTorqueSensorEnabled = cfg.SensorEnabled;
            DynamometerSlaveId = cfg.DynamometerSlaveId == 0 ? (byte)2 : cfg.DynamometerSlaveId;
            SensorSlaveId = cfg.SensorSlaveId == 0 ? (byte)1 : cfg.SensorSlaveId;
            DynamometerTorqueRegister = cfg.DynamometerTorqueRegister == 0
                ? TorqueSensorRegisterParser.DefaultTorqueSetRegister
                : cfg.DynamometerTorqueRegister;
        }
        finally
        {
            _suppressExternalSettingsSave = false;
        }
    }

    private void SaveExternalSettings()
    {
        if (_suppressExternalSettingsSave) return;
        Save();
    }

    private void LoadRelaySettings()
    {
        if (_store is null) return;
        _suppressRelaySettingsSave = true;
        try
        {
            var cfg = _store.Load();
            IsRelayEnabled = cfg.RelayEnabled;
            RelaySlaveId = cfg.RelaySlaveId == 0 ? (byte)1 : cfg.RelaySlaveId;
            RelayStartRegister = cfg.RelayStartRegister;
            RelayQuantity = cfg.RelayQuantity == 0 ? (ushort)1 : cfg.RelayQuantity;
            RelayOffValue = cfg.RelayOffValue;
            RelayOnValue = cfg.RelayOnValue;
            RelayOffDelayMs = Math.Max(0, cfg.RelayOffDelayMs);
        }
        finally
        {
            _suppressRelaySettingsSave = false;
        }
    }

    private void SaveRelaySettings()
    {
        if (_suppressRelaySettingsSave) return;
        Save();
    }

    private void LoadDynamometerSettings()
    {
        if (_store is null) return;
        _suppressDynamometerSettingsSave = true;
        try
        {
            var cfg = _store.Load();
            DynamometerMaxStep = Math.Clamp(cfg.DynamometerMaxStep, 1, 255);
            DynamometerRangeMaxNm = cfg.DynamometerRangeMaxNm > 0 ? cfg.DynamometerRangeMaxNm : 50;
            CalibrationSettleDelayMs = Math.Max(CalibrationSettleDelayMinMs, cfg.CalibrationSettleDelayMs);
            DynamometerTargetTorqueNm = Math.Max(0, cfg.DynamometerTargetTorqueNm);
            DynamometerRangeTablePath = cfg.DynamometerRangeTablePath ?? string.Empty;

            _dynamometerTorqueTable = null;
            if (!string.IsNullOrWhiteSpace(DynamometerRangeTablePath) && File.Exists(DynamometerRangeTablePath))
            {
                try
                {
                    var table = DynamometerTorqueTableCsv.Load(DynamometerRangeTablePath, DynamometerRangeMaxNm);
                    _dynamometerTorqueTable = table;
                    DynamometerMaxStep = table.Points.Max(p => p.Step);
                    DynamometerRangeMaxNm = table.RangeMaxNm;
                    DynamometerRangeTableStatus = $"已加载量程表: {Path.GetFileName(DynamometerRangeTablePath)}";
                }
                catch (Exception ex)
                {
                    DynamometerRangeTableStatus = $"量程表加载失败: {ex.Message}";
                }
            }
            else
            {
                DynamometerRangeTableStatus = "未加载量程表";
            }

            // 同时加载负载序列文件路径和步数
            if (!string.IsNullOrWhiteSpace(cfg.LoadSequencePath) && File.Exists(cfg.LoadSequencePath))
            {
                try
                {
                    var steps = LoadSequenceParser.ParseCsv(cfg.LoadSequencePath);
                    SetLoadSteps(steps, $"已加载 {steps.Count} 个负载步骤");
                    LoadSequencePath = cfg.LoadSequencePath;
                }
                catch
                {
                    LoadSequenceStatus = "负载序列加载失败";
                }
            }
        }
        finally
        {
            _suppressDynamometerSettingsSave = false;
        }

        OnPropertyChanged(nameof(HasDynamometerRangeTable));
        RefreshCommandStates();
    }

    private void SaveDynamometerSettings()
    {
        if (_suppressDynamometerSettingsSave) return;
        Save();
    }

    private void ApplyDynamometerRangeTable(DynamometerTorqueTable table, string path)
    {
        _dynamometerTorqueTable = table;
        DynamometerMaxStep = table.Points.Max(p => p.Step);
        DynamometerRangeMaxNm = table.RangeMaxNm;
        DynamometerRangeTablePath = path;
        DynamometerRangeTableStatus = $"已加载量程表: {Path.GetFileName(path)}";
        OnPropertyChanged(nameof(HasDynamometerRangeTable));
        SaveDynamometerSettings();
        RefreshCommandStates();
    }

    [RelayCommand]
    private void LoadSequenceFile(string path)
    {
        try
        {
            var steps = LoadSequenceParser.ParseCsv(path);
            SetLoadSteps(
                steps,
                $"已加载 {steps.Count} 个步骤: {Path.GetFileName(path)}",
                path);
        }
        catch (Exception ex)
        {
            LoadSequenceStatus = $"加载失败: {ex.Message}";
        }
    }

    public List<LoadSequenceStep> GetLoadStepsSnapshot()
        => LoadSteps.Select(CloneLoadStep).ToList();

    public void ApplyConfiguredLoadSteps(IEnumerable<LoadSequenceStep> steps)
    {
        var snapshot = steps.Select(CloneLoadStep).ToList();
        SetLoadSteps(snapshot, $"已配置 {snapshot.Count} 个步骤");
    }

    private void SetLoadSteps(IEnumerable<LoadSequenceStep> steps, string statusText, string? path = null)
    {
        LoadSteps.Clear();
        var ordered = steps.OrderBy(s => s.StepIndex).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var cloned = CloneLoadStep(ordered[i]);
            cloned.StepIndex = i + 1;
            LoadSteps.Add(cloned);
        }

        LoadSequencePath = path ?? string.Empty;
        LoadSequenceStatus = statusText;
    }

    private async Task WriteDynamometerStepWithRetryAsync(ushort stepValue, string description, CancellationToken ct)
    {
        const int maxAttempts = 3;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _dynamometerRequestGate.RunAsync(
                    innerCt => _modbus.WriteRegisterAsync(
                        DynamometerSlaveId,
                        DynamometerTorqueRegister,
                        stepValue,
                        ModbusPriority.High,
                        innerCt),
                    ct);

                WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
                WriteValue = stepValue.ToString(CultureInfo.InvariantCulture);
                AppendOperationResult(attempt == 1
                    ? $"测功机扭矩写入成功: slave={DynamometerSlaveId}, reg=0x{DynamometerTorqueRegister:X4}, value={stepValue} ({description})"
                    : $"测功机扭矩写入成功(重试{attempt - 1}次): value={stepValue} ({description})");
                return;
            }
            catch (Exception ex) when (IsTransientModbusWriteError(ex) && attempt < maxAttempts)
            {
                lastError = ex;
                await Task.Delay(100 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        throw new InvalidOperationException($"测功机扭矩写入失败: {lastError?.Message ?? "未知错误"}", lastError);
    }

    private async Task<TorqueSampleStats> SampleTorqueStatsWithRetryAsync(int sampleCount, int sampleGapMs, CancellationToken ct)
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= CalibrationSampleMaxAttempts; attempt++)
        {
            try
            {
                return await SampleTorqueStatsAsync(sampleCount, sampleGapMs, ct);
            }
            catch (Exception ex) when (IsTransientModbusReadError(ex) && attempt < CalibrationSampleMaxAttempts)
            {
                lastError = ex;
                await Task.Delay(200 * attempt, ct);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        throw new InvalidOperationException(
            $"校准采样失败(已重试{CalibrationSampleMaxAttempts - 1}次): {lastError?.Message ?? "未知错误"}",
            lastError);
    }

    private async Task<TorqueSampleStats> SampleTorqueStatsAsync(int sampleCount, int sampleGapMs, CancellationToken ct)
    {
        if (sampleCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleCount));

        var values = new List<double>(sampleCount);
        for (var i = 0; i < sampleCount; i++)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(CalibrationSensorReadTimeoutMs);
            var reading = await _torqueSensorReader.ReadAsync(SensorSlaveId, ModbusPriority.Normal, readCts.Token);
            values.Add(reading.Torque);
            if (i < sampleCount - 1)
                await Task.Delay(sampleGapMs, ct);
        }

        return new TorqueSampleStats(values.Average(), values.Min(), values.Max(), values.Count);
    }

    private async Task<ushort?> TryReadDynamometerStepValueAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= CalibrationReadbackMaxAttempts; attempt++)
        {
            try
            {
                var values = await _dynamometerRequestGate.RunAsync(
                    innerCt => _modbus.ReadHoldingRegistersAsync(
                        DynamometerSlaveId,
                        DynamometerTorqueRegister,
                        1,
                        ModbusPriority.Normal,
                        innerCt),
                    ct);
                return values.Length > 0 ? values[0] : null;
            }
            catch (Exception ex) when (IsTransientModbusReadError(ex) && attempt < CalibrationReadbackMaxAttempts)
            {
                await Task.Delay(100 * attempt, ct);
            }
            catch
            {
                break;
            }
        }

        return null;
    }

    private void PublishCalibrationStarted(DynamometerCalibrationSessionStarted payload)
        => _dispatcher.Invoke(() => DynamometerCalibrationStarted?.Invoke(payload));

    private void PublishCalibrationStepCaptured(DynamometerCalibrationStepSample payload)
        => _dispatcher.Invoke(() => DynamometerCalibrationStepCaptured?.Invoke(payload));

    private void PublishCalibrationCompleted(DynamometerCalibrationSessionCompleted payload)
        => _dispatcher.Invoke(() => DynamometerCalibrationCompleted?.Invoke(payload));

    private readonly record struct TorqueSampleStats(double AverageNm, double MinNm, double MaxNm, int Count);

    private static string BuildRangeTablePath(double rangeMaxNm)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "data", "DynamometerTables");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, DynamometerTorqueTableCsv.BuildDefaultFileName(rangeMaxNm));
    }

    public void SetTestRunning(bool running)
    {
        IsTestRunning = running;
        SensorMonitor.SetExternalPause(false);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    public void ApplyFromTestConfig(TestConfig config)
    {
        IsDynamometerEnabled = config.DynamometerEnabled;
        IsTorqueSensorEnabled = config.SensorEnabled;
        if (!IsDynamometerEnabled && !IsTorqueSensorEnabled && config.ModbusEnabled)
            IsDynamometerEnabled = true;

        DynamometerSlaveId = config.DynamometerSlaveId == 0
            ? config.ModbusSlaveId == 0 ? (byte)2 : config.ModbusSlaveId
            : config.DynamometerSlaveId;
        SensorSlaveId = config.SensorSlaveId == 0 ? (byte)1 : config.SensorSlaveId;
        DynamometerTorqueRegister = config.DynamometerTorqueRegister == 0
            ? TorqueSensorRegisterParser.DefaultTorqueSetRegister
            : config.DynamometerTorqueRegister;

        SetLoadSteps(
            config.LoadSteps,
            config.LoadSteps.Count > 0 ? $"已加载 {config.LoadSteps.Count} 个步骤" : "未加载");

        _syncingCombinedEnable = true;
        IsModbusEnabled = IsDynamometerEnabled || IsTorqueSensorEnabled || IsRelayEnabled;
        _syncingCombinedEnable = false;

        SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, SensorSlaveId);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
        SaveExternalSettings();
    }

    private static LoadSequenceStep CloneLoadStep(LoadSequenceStep step)
        => new()
        {
            StepIndex = step.StepIndex,
            Mode = step.Mode,
            SlaveId = step.SlaveId,
            Register = step.Register,
            Value = step.Value,
            TargetTorqueNm = step.TargetTorqueNm,
            DurationHours = step.DurationHours,
            Description = step.Description,
            VelocityRpm = step.VelocityRpm,
            VelocityMotionMode = step.VelocityMotionMode,
            VelocityForwardSeconds = step.VelocityForwardSeconds,
            VelocityReverseSeconds = step.VelocityReverseSeconds,
            VelocityStopMs = step.VelocityStopMs,
            VelocityAccelMs = step.VelocityAccelMs,
            VelocityDecelMs = step.VelocityDecelMs,
            PositionA = step.PositionA,
            PositionB = step.PositionB,
            PositionWindow = step.PositionWindow,
            ProfileVelocity = step.ProfileVelocity,
            AccelMs = step.AccelMs,
            DecelMs = step.DecelMs,
            MotorTargetTorque = step.MotorTargetTorque,
            MotorTorqueMaxSpeed = step.MotorTorqueMaxSpeed,
            MotorTorqueRampMs = step.MotorTorqueRampMs,
        };

    partial void OnIsModbusEnabledChanged(bool value)
    {
        if (_isReloadingSettings)
        {
            RefreshCommandStates();
            UpdatePeripheralAvailability();
            return;
        }

        if (_syncingCombinedEnable)
        {
            RefreshCommandStates();
            UpdatePeripheralAvailability();
            return;
        }

        if (!value)
        {
            IsDynamometerEnabled = false;
            IsTorqueSensorEnabled = false;
            IsRelayEnabled = false;
        }
        else if (!IsDynamometerEnabled && !IsTorqueSensorEnabled && !IsRelayEnabled)
        {
            IsDynamometerEnabled = true;
        }

        RefreshCommandStates();
        UpdatePeripheralAvailability();
        SaveExternalSettings();
    }

    partial void OnIsDynamometerEnabledChanged(bool value)
    {
        if (_isReloadingSettings)
            return;

        SyncCombinedEnable();
        RefreshCommandStates();
        UpdatePeripheralAvailability();
        SaveExternalSettings();
    }

    partial void OnIsTorqueSensorEnabledChanged(bool value)
    {
        if (_isReloadingSettings)
            return;

        SyncCombinedEnable();
        SensorMonitor.SetConfiguration(value, SensorSlaveId);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
        SaveExternalSettings();
    }

    partial void OnIsRelayEnabledChanged(bool value)
    {
        if (_isReloadingSettings)
            return;

        SyncCombinedEnable();
        SaveRelaySettings();
        RefreshCommandStates();
        UpdatePeripheralAvailability();
        SaveExternalSettings();
    }

    partial void OnSensorSlaveIdChanged(byte value)
    {
        if (value == 0)
        {
            SensorSlaveId = 1;
            return;
        }

        SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, value);
        SaveExternalSettings();
    }

    partial void OnDynamometerSlaveIdChanged(byte value)
    {
        if (value == 0)
        {
            DynamometerSlaveId = 2;
            return;
        }

        SaveExternalSettings();
    }

    partial void OnDynamometerTorqueRegisterChanged(ushort value)
    {
        if (value == 0)
        {
            DynamometerTorqueRegister = TorqueSensorRegisterParser.DefaultTorqueSetRegister;
            return;
        }

        WriteAddress = $"0x{value:X4}";
        SaveExternalSettings();
    }

    partial void OnManualTorqueValueChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, DynamometerMaxStep);
        if (clamped != value)
        {
            ManualTorqueValue = clamped;
            return;
        }

        WriteValue = clamped.ToString();
    }

    partial void OnDynamometerMaxStepChanged(int value)
    {
        var clamped = Math.Clamp(value, 1, 255);
        if (clamped != value)
        {
            DynamometerMaxStep = clamped;
            return;
        }

        if (ManualTorqueValue > clamped)
            ManualTorqueValue = clamped;

        SaveDynamometerSettings();
    }

    partial void OnDynamometerRangeMaxNmChanged(double value)
    {
        if (value <= 0)
        {
            DynamometerRangeMaxNm = 50;
            return;
        }

        SaveDynamometerSettings();
    }

    partial void OnCalibrationSettleDelayMsChanged(int value)
    {
        if (value < CalibrationSettleDelayMinMs)
        {
            CalibrationSettleDelayMs = CalibrationSettleDelayMinMs;
            return;
        }

        SaveDynamometerSettings();
    }

    partial void OnDynamometerTargetTorqueNmChanged(double value)
    {
        if (value < 0)
        {
            DynamometerTargetTorqueNm = 0;
            return;
        }

        SaveDynamometerSettings();
    }

    partial void OnRelaySlaveIdChanged(byte value)
    {
        if (value == 0)
        {
            RelaySlaveId = 1;
            return;
        }

        SaveRelaySettings();
    }

    partial void OnRelayStartRegisterChanged(ushort value)
    {
        SaveRelaySettings();
    }

    partial void OnRelayQuantityChanged(ushort value)
    {
        if (value == 0)
        {
            RelayQuantity = 1;
            return;
        }

        SaveRelaySettings();
    }

    partial void OnRelayOffValueChanged(ushort value)
    {
        SaveRelaySettings();
    }

    partial void OnRelayOnValueChanged(ushort value)
    {
        SaveRelaySettings();
    }

    partial void OnRelayOffDelayMsChanged(int value)
    {
        if (value < 0)
        {
            RelayOffDelayMs = 0;
            return;
        }

        SaveRelaySettings();
    }

    private void SyncCombinedEnable()
    {
        var combined = IsDynamometerEnabled || IsTorqueSensorEnabled || IsRelayEnabled;
        if (IsModbusEnabled == combined)
            return;

        _syncingCombinedEnable = true;
        IsModbusEnabled = combined;
        _syncingCombinedEnable = false;
    }

    private bool CanReadWrite() => IsConnected && !IsCalibratingDynamometer;
    private bool CanWriteDynamometerTorque() => IsDynamometerControlEditable && !IsCalibratingDynamometer;
    private bool CanWriteDynamometerTorqueByTarget() => IsDynamometerControlEditable && HasDynamometerRangeTable && !IsCalibratingDynamometer;
    private bool CanCalibrateDynamometerRangeTable() => IsDynamometerControlEditable && IsTorqueSensorEnabled && !IsCalibratingDynamometer;
    private bool CanRelayControl() => IsRelayControlEditable;

    private void OnStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            ApplyConnectionStatus(status);
            RefreshCommandStates();
            UpdatePeripheralAvailability();
        });
    }

    private void ApplyConnectionStatus(ModbusConnectionStatus status)
    {
        IsConnected = status == ModbusConnectionStatus.Connected;
        var cfg = _modbus.CurrentConfig;
        StatusText = status switch
        {
            ModbusConnectionStatus.Connected => cfg != null ? $"已连接 {cfg.PortName} {cfg.BaudRate}bps" : "已连接",
            ModbusConnectionStatus.Disconnected => "未连接",
            ModbusConnectionStatus.Error => "连接错误",
            _ => "未知"
        };
    }

    private void RefreshCommandStates()
    {
        ReadRegistersCommand.NotifyCanExecuteChanged();
        WriteRegisterCommand.NotifyCanExecuteChanged();
        WriteDynamometerTorqueCommand.NotifyCanExecuteChanged();
        WriteDynamometerTorqueByTargetCommand.NotifyCanExecuteChanged();
        CalibrateDynamometerRangeTableCommand.NotifyCanExecuteChanged();
        WriteRelayOffCommand.NotifyCanExecuteChanged();
        WriteRelayOnCommand.NotifyCanExecuteChanged();
        ExecuteRelayPowerCycleCommand.NotifyCanExecuteChanged();
    }

    private void UpdatePeripheralAvailability()
    {
        OnPropertyChanged(nameof(IsDynamometerControlEditable));
        OnPropertyChanged(nameof(IsSensorReadable));
        OnPropertyChanged(nameof(IsRelayConfigEditable));
        OnPropertyChanged(nameof(IsRelayControlEditable));
    }

    private static ushort ParseUshort(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.Parse(s[2..], System.Globalization.NumberStyles.HexNumber);

        return ushort.Parse(s);
    }

    private static bool IsTransientModbusWriteError(Exception ex)
        => ex is TimeoutException or InvalidDataException or IOException;

    private static bool IsTransientModbusReadError(Exception ex)
        => ex is TimeoutException or InvalidDataException or IOException;

    private void AppendOperationResult(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _operationLogLines.Enqueue(line);
        while (_operationLogLines.Count > MaxOperationLogLines)
            _operationLogLines.Dequeue();

        ReadResult = string.Join(Environment.NewLine, _operationLogLines);
    }

    public void Dispose()
    {
        StopLogRecorder();
        _modbus.StatusChanged -= OnStatusChanged;
        SensorMonitor.Dispose();
    }
}
