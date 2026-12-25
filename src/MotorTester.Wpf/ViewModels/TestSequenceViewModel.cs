using System.IO;
using System.Globalization;
using System.Windows;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Configuration;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Core.Safety;
using MotorTester.Core.Settings;
using MotorTester.Core.TestSequence;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

public partial class SequenceRecordFieldItem : ObservableObject
{
    public string FieldName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isPowerCycleSelected;
}

public partial class TestSequenceViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly ISettingsService        _settings;
    private readonly IUiDispatcher           _dispatcher;
    private readonly ICanOpenRouter          _router;
    private readonly ICanBus                 _canBus;
    private readonly ISdoSnapshotStore       _sdoSnapshotStore;
    private readonly ISdoTelemetryService    _sdoTelemetryService;
    private readonly IModbusClient           _modbus;
    private readonly ISdoClient              _sdo;
    private readonly ITorqueSensorReader     _torqueSensorReader;
    private readonly ITorqueTelemetryCache   _torqueTelemetryCache;
    private readonly ModbusViewModel         _modbusVm;
    private readonly INodeCommandBroker      _broker;
    private readonly ProtocolTimings         _timings;

    private IMotorController?       _motor;
    private TestSequenceEngine?     _engine;
    private IDisposable?            _testLease;
    private NodeTestSequenceStore?  _testSequenceStore;
    private CancellationTokenSource? _saveDebounceCts;
    private byte                    _nodeId = 1;

    // ── 节点配置 ────────────────────────────────────────────
    [ObservableProperty] private string _nodeIdInput = "";
    [ObservableProperty] private string _activeNodeId = "未选择";

    // ── 模式选择 ───────────────────────────────────────────
    [ObservableProperty] private TestMode _selectedMode = TestMode.Velocity;

    // ── 速度模式参数 ────────────────────────────────────────
    [ObservableProperty] private int _velocityRpm = 100;
    [ObservableProperty] private double _forwardSeconds = 2.0;
    [ObservableProperty] private double _reverseSeconds = 2.0;
    [ObservableProperty] private int _velStopMs = 500;
    [ObservableProperty] private VelocityMotionMode _velocityMotionMode = VelocityMotionMode.Bidirectional;
    [ObservableProperty] private int _velocityAccelMs = 200;
    [ObservableProperty] private int _velocityDecelMs = 200;

    // ── 位置模式参数 ────────────────────────────────────────
    [ObservableProperty] private int _positionA = 10000;
    [ObservableProperty] private int _positionB = -10000;
    [ObservableProperty] private int _positionWindow = 50;
    [ObservableProperty] private int _profileVelocity = 500;
    [ObservableProperty] private int _accelMs = 200;
    [ObservableProperty] private int _decelMs = 200;

    // ── 力矩模式参数 ────────────────────────────────────────
    [ObservableProperty] private int _targetTorque = 500;
    [ObservableProperty] private int _torqueMaxSpeed = 1000;
    [ObservableProperty] private int _torqueRampMs = 200;

    // ── 公共参数 ───────────────────────────────────────────
    [ObservableProperty] private int _stopTimeS = 3;
    [ObservableProperty] private double _runDurationHours = 1.0;
    [ObservableProperty] private int _loadSequenceCycles = 1;

    // ── EEPROM 测试 ─────────────────────────────────────────
    [ObservableProperty] private string _eepromCsvPath = "";
    [ObservableProperty] private int _eepromLoopCount = 1;
    [ObservableProperty] private bool _eepromWriteParamsEnabled = true;
    [ObservableProperty] private bool _eepromZeroTestEnabled;
    [ObservableProperty] private int _eepromZeroTolerance = 100;
    [ObservableProperty] private int _eepromMoveVelocity = 100;
    [ObservableProperty] private int _eepromMoveDurationMs = 2000;

    // ── 阈值参数 ───────────────────────────────────────────
    [ObservableProperty] private double _currentThreshold = 10.0;
    [ObservableProperty] private double _torqueThreshold = 80.0;
    [ObservableProperty] private double _coilTemperatureThreshold = 70.0;
    [ObservableProperty] private double _moduleTemperatureThreshold = 70.0;
    [ObservableProperty] private double _voltageMinThreshold = 20.0;
    [ObservableProperty] private double _voltageMaxThreshold = 60.0;

    // ── 采集参数 ───────────────────────────────────────────
    [ObservableProperty] private int _collectionTimeS = 1;
    [ObservableProperty] private string _recordFilePath = "";
    [ObservableProperty] private bool _isRecordEnabled = true;
    [ObservableProperty] private int _powerRecoverRetryCount = 3;
    [ObservableProperty] private string _userSetTorqueNmText = "";

    public ObservableCollection<SequenceRecordFieldItem> RecordFields { get; } = [];

    // ── Modbus 带载序列 ─────────────────────────────────────
    [ObservableProperty] private string _modbusSequenceStatus = "未加载负载序列";

    // ── CIA402 状态 ────────────────────────────────────────
    [ObservableProperty] private Cia402State _motorState = Cia402State.Unknown;

    // ── 状态显示 ─────────────────────────────────────────────
    [ObservableProperty] private string _stateText    = "停止";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private int    _completedLoops;
    [ObservableProperty] private string _progressPrimaryLabel = "已完成时长(h)";
    [ObservableProperty] private string _progressPrimaryValue = "0.000";
    [ObservableProperty] private string _progressSecondaryLabel = "未完成时长(h)";
    [ObservableProperty] private string _progressSecondaryValue = "0.000";
    [ObservableProperty] private string _currentTaskDurationText = "0.000";
    [ObservableProperty] private double _phaseProgress;   // 0~1，用于 ProgressBar
    [ObservableProperty] private double _totalElapsedS;
    [ObservableProperty] private bool   _isRunning;
    [ObservableProperty] private bool   _hasAlarm;
    [ObservableProperty] private string _alarmText = "";

    // ── 电机状态 ─────────────────────────────────────────────
    [ObservableProperty] private string _motorStateText  = "Unknown";
    [ObservableProperty] private string _motorStateColor = "#888888";

    // ── 运行日志 ─────────────────────────────────────────────
    private const int MaxRunLogLines = 600;
    private readonly Queue<string> _runLogLines = new();
    [ObservableProperty] private string _runLog = "";
    [ObservableProperty] private bool _autoScrollLog = true;

    public TestSequenceViewModel(
        IMotorControllerFactory factory,
        ISettingsService settings,
        IUiDispatcher dispatcher,
        ICanOpenRouter router,
        ICanBus canBus,
        ISdoSnapshotStore sdoSnapshotStore,
        ISdoTelemetryService sdoTelemetryService,
        IModbusClient modbus,
        ITorqueSensorReader torqueSensorReader,
        ITorqueTelemetryCache torqueTelemetryCache,
        ModbusViewModel modbusVm,
        INodeCommandBroker broker,
        ProtocolTimings timings,
        ISdoClient sdo)
    {
        _factory    = factory;
        _settings   = settings;
        _dispatcher = dispatcher;
        _router     = router;
        _canBus     = canBus;
        _sdoSnapshotStore = sdoSnapshotStore;
        _sdoTelemetryService = sdoTelemetryService;
        _modbus     = modbus;
        _sdo        = sdo;
        _torqueSensorReader = torqueSensorReader;
        _torqueTelemetryCache = torqueTelemetryCache;
        _modbusVm   = modbusVm;
        _broker     = broker;
        _timings    = timings;

        InitializeRecordFields();
        NodeIdInput = _settings.Current.Protocol.DefaultNodeId.ToString();
    }

    /// <summary>供 XAML 绑定 Modbus 开关</summary>
    public ModbusViewModel ModbusVm => _modbusVm;
    public bool IsVelocityBidirectional => VelocityMotionMode == VelocityMotionMode.Bidirectional;

    partial void OnVelocityMotionModeChanged(VelocityMotionMode value)
    {
        OnPropertyChanged(nameof(IsVelocityBidirectional));
    }

    partial void OnPowerRecoverRetryCountChanged(int value)
    {
        if (value < 1)
            PowerRecoverRetryCount = 1;
        ScheduleSaveSettings();
    }

    partial void OnRunDurationHoursChanged(double value)
    {
        if (!IsRunning)
            ResetStatusSummaryFromConfig();
        ScheduleSaveSettings();
    }

    partial void OnLoadSequenceCyclesChanged(int value)
    {
        if (value < 0)
        {
            LoadSequenceCycles = 0;
            return;
        }

        if (!IsRunning)
            ResetStatusSummaryFromConfig();
        ScheduleSaveSettings();
    }

    partial void OnEepromLoopCountChanged(int value)
    {
        if (value < 0)
        {
            EepromLoopCount = 0;
            return;
        }

        if (!IsRunning)
            ResetStatusSummaryFromConfig();
        ScheduleSaveSettings();
    }

    partial void OnEepromWriteParamsEnabledChanged(bool value) => ScheduleSaveSettings();
    partial void OnEepromZeroTestEnabledChanged(bool value) => ScheduleSaveSettings();

    partial void OnEepromZeroToleranceChanged(int value)
    {
        if (value < 0)
        {
            EepromZeroTolerance = 0;
            return;
        }

        ScheduleSaveSettings();
    }

    partial void OnEepromMoveVelocityChanged(int value)
    {
        if (value < 0)
        {
            EepromMoveVelocity = 0;
            return;
        }

        ScheduleSaveSettings();
    }

    partial void OnEepromMoveDurationMsChanged(int value)
    {
        if (value < 0)
        {
            EepromMoveDurationMs = 0;
            return;
        }

        ScheduleSaveSettings();
    }

    partial void OnEepromCsvPathChanged(string value) => ScheduleSaveSettings();

    // ── 参数修改自动保存（500ms 防抖）─────────────────────────
    partial void OnSelectedModeChanged(TestMode value) => ScheduleSaveSettings();
    partial void OnVelocityRpmChanged(int value) => ScheduleSaveSettings();
    partial void OnForwardSecondsChanged(double value) => ScheduleSaveSettings();
    partial void OnReverseSecondsChanged(double value) => ScheduleSaveSettings();
    partial void OnVelStopMsChanged(int value) => ScheduleSaveSettings();
    partial void OnVelocityAccelMsChanged(int value) => ScheduleSaveSettings();
    partial void OnVelocityDecelMsChanged(int value) => ScheduleSaveSettings();
    partial void OnPositionAChanged(int value) => ScheduleSaveSettings();
    partial void OnPositionBChanged(int value) => ScheduleSaveSettings();
    partial void OnPositionWindowChanged(int value) => ScheduleSaveSettings();
    partial void OnProfileVelocityChanged(int value) => ScheduleSaveSettings();
    partial void OnAccelMsChanged(int value) => ScheduleSaveSettings();
    partial void OnDecelMsChanged(int value) => ScheduleSaveSettings();
    partial void OnTargetTorqueChanged(int value) => ScheduleSaveSettings();
    partial void OnTorqueMaxSpeedChanged(int value) => ScheduleSaveSettings();
    partial void OnTorqueRampMsChanged(int value) => ScheduleSaveSettings();
    partial void OnStopTimeSChanged(int value) => ScheduleSaveSettings();
    partial void OnCurrentThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnTorqueThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnCoilTemperatureThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnModuleTemperatureThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnVoltageMinThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnVoltageMaxThresholdChanged(double value) => ScheduleSaveSettings();
    partial void OnCollectionTimeSChanged(int value) => ScheduleSaveSettings();
    partial void OnRecordFilePathChanged(string value) => ScheduleSaveSettings();

    private void LoadSettings()
    {
        var s = _testSequenceStore?.Load() ?? new TestSequenceSettings();

        SelectedMode       = s.Mode;
        VelocityRpm        = s.VelocityRpm;
        ForwardSeconds     = s.ForwardSeconds;
        ReverseSeconds     = s.ReverseSeconds;
        VelStopMs          = s.VelStopMs;
        VelocityMotionMode = s.VelocityMotionMode;
        VelocityAccelMs    = s.VelocityAccelMs;
        VelocityDecelMs    = s.VelocityDecelMs;
        PositionA          = s.PositionA;
        PositionB          = s.PositionB;
        PositionWindow     = s.PositionWindow;
        ProfileVelocity    = s.ProfileVelocity;
        AccelMs            = s.AccelMs;
        DecelMs            = s.DecelMs;
        TargetTorque       = s.TargetTorque;
        TorqueMaxSpeed     = s.TorqueMaxSpeed;
        TorqueRampMs       = s.TorqueRampMs;
        StopTimeS          = s.StopTimeS;
        RunDurationHours   = s.RunDurationHours;
        LoadSequenceCycles = Math.Max(0, s.LoadSequenceCycles);
        EepromCsvPath      = s.EepromCsvPath ?? "";
        EepromLoopCount    = Math.Max(0, s.EepromLoopCount);
        EepromWriteParamsEnabled = s.EepromWriteParamsEnabled;
        EepromZeroTestEnabled = s.EepromZeroTestEnabled;
        EepromZeroTolerance = Math.Max(0, s.EepromZeroTolerance);
        EepromMoveVelocity = Math.Max(0, s.EepromMoveVelocity);
        EepromMoveDurationMs = Math.Max(0, s.EepromMoveDurationMs);
        CurrentThreshold   = s.CurrentThreshold;
        TorqueThreshold    = s.TorqueThreshold;

        CoilTemperatureThreshold = s.CoilTemperatureThreshold;
        ModuleTemperatureThreshold = s.ModuleTemperatureThreshold;
        VoltageMinThreshold  = s.VoltageMinThreshold;
        VoltageMaxThreshold  = s.VoltageMaxThreshold;
        CollectionTimeS    = s.CollectionTimeS;
        RecordFilePath     = s.RecordFilePath;
        if (string.IsNullOrWhiteSpace(RecordFilePath))
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "persist", "TestData");
            Directory.CreateDirectory(dir);
            RecordFilePath = Path.Combine(dir, $"test_node{_nodeId}.xlsx");
        }
        ApplyRecordFieldSelection(s.RecordFields);
        ApplyPowerCycleFieldSelection(s.PowerCycleRecordFields);
        PowerRecoverRetryCount = Math.Max(1, s.PowerRecoverRetryCount);
        ResetStatusSummaryFromConfig();
    }

    // ── 节点切换 ────────────────────────────────────────────

    private bool SetNode(byte nodeId)
    {
        if (nodeId == 0) return false;
        _nodeId = nodeId;
        ReleaseWriteLease();
        DisposeEngine();
        if (_motor is not null)
        {
            _motor.StateChanged -= OnMotorStateChangedFromDevice;
            (_motor as IDisposable)?.Dispose();
        }
        _motor = _factory.Create(nodeId);
        ActiveNodeId = $"节点 0x{nodeId:X2}";

        // 创建节点独立的耐久参数存储并加载（禁止自动保存，避免生成 yaml 文件）
        _testSequenceStore = new NodeTestSequenceStore(nodeId);
        _suppressAutoSave = true;
        LoadSettings();
        _suppressAutoSave = false;

        // 订阅电机状态变化
        _motor.StateChanged += OnMotorStateChangedFromDevice;
        MotorState = _motor.State;

        return true;
    }

    [RelayCommand]
    private void ApplyNodeId()
    {
        var input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out var id1) && SetNode(id1)
            : byte.TryParse(input, out var id2) && SetNode(id2);
        if (!ok) ActiveNodeId = "节点 ID 无效";
        else StartTestCommand.NotifyCanExecuteChanged();
    }

    /// <summary>由外部（MainViewModel）统一设置节点 ID</summary>
    public void SetNodeId(byte nodeId)
    {
        NodeIdInput = nodeId.ToString();
        if (SetNode(nodeId))
            StartTestCommand.NotifyCanExecuteChanged();
    }

    private void OnMotorStateChangedFromDevice(Cia402State state)
    {
        _dispatcher.Invoke(() =>
        {
            MotorState = state;
            (MotorStateText, MotorStateColor) = state switch
            {
                Cia402State.Fault              => ("Fault", "#E74C3C"),
                Cia402State.SwitchOnDisabled   => ("Disabled", "#95A5A6"),
                Cia402State.ReadyToSwitchOn    => ("Ready", "#F39C12"),
                Cia402State.SwitchedOn         => ("SwitchedOn", "#3498DB"),
                Cia402State.OperationEnabled   => ("Enabled", "#27AE60"),
                Cia402State.QuickStopActive    => ("QuickStop", "#E67E22"),
                _                              => ("Unknown", "#888888")
            };
        });
    }

    // ── CIA402 状态机控制 ───────────────────────────────────

    [RelayCommand]
    private async Task EnableAsync()
    {
        if (_motor is null) return;
        await _motor.EnableAsync();
    }

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (_motor is null) return;
        await _motor.DisableAsync();
    }

    [RelayCommand]
    private async Task FaultResetAsync()
    {
        if (_motor is null) return;
        await _motor.FaultResetAsync();
    }

    [RelayCommand]
    private async Task QuickStopAsync()
    {
        if (_motor is null) return;
        await _motor.QuickStopAsync();
    }

    [RelayCommand]
    private async Task ReadVelocityAccelDecelAsync()
    {
        if (_motor is null) return;
        var accel = await _motor.ReadVelocityAccelAsync();
        if (accel.HasValue) VelocityAccelMs = accel.Value;
        var decel = await _motor.ReadVelocityDecelAsync();
        if (decel.HasValue) VelocityDecelMs = decel.Value;
    }

    [RelayCommand]
    private async Task ReadProfileAccelDecelAsync()
    {
        if (_motor is null) return;
        var accel = await _motor.ReadProfileAccelAsync();
        if (accel.HasValue) AccelMs = accel.Value;
        var decel = await _motor.ReadProfileDecelAsync();
        if (decel.HasValue) DecelMs = decel.Value;
    }

    // ── 测试控制 ─────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void StartTest()
    {
        if (_motor is null) return;

        if (SelectedMode == TestMode.Eeprom)
        {
            if (!EepromWriteParamsEnabled && !EepromZeroTestEnabled)
            {
                MessageBox.Show(
                    "请至少勾选一种 EEPROM 测试方式（写入指定参数 / 记录零点）。",
                    "无法开始测试",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!_modbusVm.IsRelayEnabled)
            {
                MessageBox.Show(
                    "EEPROM 测试需要启用继电器模块。请先在“外设设置”中启用继电器。",
                    "无法开始测试",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!_modbusVm.IsConnected)
            {
                MessageBox.Show(
                    "EEPROM 测试需要 Modbus 已连接。请先在“外设设置”中连接 Modbus。",
                    "无法开始测试",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (EepromWriteParamsEnabled)
            {
                if (string.IsNullOrWhiteSpace(EepromCsvPath) || !File.Exists(EepromCsvPath))
                {
                    MessageBox.Show(
                        "请先选择有效的 EEPROM 测试参数 CSV 文件。",
                        "无法开始测试",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                try
                {
                    var eepromRows = ParameterCsvImportFile.Parse(EepromCsvPath)
                        .Where(r => r.Index != 0x2006)
                        .ToList();
                    if (eepromRows.Count == 0)
                        throw new InvalidDataException("CSV 中没有可导入参数（0x2006 已跳过）。");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(
                        $"EEPROM 测试参数文件无效：{ex.Message}",
                        "无法开始测试",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
            }
        }

        if (SelectedMode != TestMode.Eeprom && IsLoadSequenceEnabled() && !_modbusVm.HasDynamometerRangeTable)
        {
            MessageBox.Show(
                "已启用负载序列，但未加载有效量程表。请先在“外设联动/测功机”中加载量程表后再开始测试。",
                "无法开始测试",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (SelectedMode != TestMode.Eeprom && IsLoadSequenceEnabled() && GetPowerCycleRecordFields().Count > 0 && !_modbusVm.IsRelayEnabled)
        {
            MessageBox.Show(
                "记录字段已勾选“上下电记录”，但继电器模块未启用。请先在“外设设置”中启用继电器。",
                "无法开始测试",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!TryAcquireWrite("TestSequence.Run", out var writeLease))
            return;

        ReleaseWriteLease();
        _testLease = writeLease;

        try
        {
            ClearRunLog();
            AutoScrollLog = true;
            AppendRunLog("准备启动耐久测试...");
            var timeRecordFields = GetSelectedRecordFields();
            var powerCycleRecordFields = GetPowerCycleRecordFields();

            var config = new TestConfig
            {
                Mode              = SelectedMode,
                VelocityRpm       = VelocityRpm,
                ForwardSeconds    = ForwardSeconds,
                ReverseSeconds    = ReverseSeconds,
                VelStopMs         = VelStopMs,
                VelocityMotionMode = VelocityMotionMode,
                VelocityAccelMs   = VelocityAccelMs,
                VelocityDecelMs   = VelocityDecelMs,
                PositionA         = PositionA,
                PositionB         = PositionB,
                PositionWindow    = PositionWindow,
                ProfileVelocity   = ProfileVelocity,
                AccelMs           = AccelMs,
                DecelMs           = DecelMs,
                TargetTorque      = TargetTorque,
                TorqueMaxSpeed    = TorqueMaxSpeed,
                TorqueRampMs      = TorqueRampMs,
                StopTimeS         = StopTimeS,
                RunDurationHours  = RunDurationHours,
                LoadSequenceCycles = Math.Max(0, LoadSequenceCycles),
                EepromCsvPath     = SelectedMode == TestMode.Eeprom ? EepromCsvPath : string.Empty,
                EepromLoopCount   = Math.Max(0, EepromLoopCount),
                EepromWriteParamsEnabled = EepromWriteParamsEnabled,
                EepromZeroTestEnabled = EepromZeroTestEnabled,
                EepromZeroTolerance = Math.Max(0, EepromZeroTolerance),
                EepromMoveVelocity = Math.Max(0, EepromMoveVelocity),
                EepromMoveDurationMs = Math.Max(0, EepromMoveDurationMs),
                CurrentThreshold  = CurrentThreshold,
                TorqueThreshold   = TorqueThreshold,
                CoilTemperatureThreshold = CoilTemperatureThreshold,
                ModuleTemperatureThreshold = ModuleTemperatureThreshold,
                VoltageMinThreshold  = VoltageMinThreshold,
                VoltageMaxThreshold  = VoltageMaxThreshold,
                CollectionTimeS   = CollectionTimeS,
                RecordFields      = timeRecordFields,
                PowerCycleRecordFields = powerCycleRecordFields,
                PowerRecoverRetryCount = Math.Max(1, PowerRecoverRetryCount),
                UserSetTorqueNm = ParseOptionalDouble(UserSetTorqueNmText),
                RecordFilePath    = SelectedMode == TestMode.Eeprom
                    ? string.Empty
                    : IsRecordEnabled && (timeRecordFields.Count > 0 || powerCycleRecordFields.Count > 0)
                        ? RecordFilePath
                        : string.Empty,
                NodeId           = _nodeId,
                ModbusEnabled     = _modbusVm.IsModbusEnabled,
                ModbusSlaveId     = _modbusVm.DynamometerSlaveId,
                LoadSteps         = _modbusVm.IsDynamometerEnabled ? [.. _modbusVm.LoadSteps] : [],
                DynamometerEnabled = _modbusVm.IsDynamometerEnabled,
                SensorEnabled = _modbusVm.IsTorqueSensorEnabled,
                DynamometerSlaveId = _modbusVm.DynamometerSlaveId,
                SensorSlaveId = _modbusVm.SensorSlaveId,
                DynamometerTorqueRegister = _modbusVm.DynamometerTorqueRegister,
                SensorStartRegister = TorqueSensorRegisterParser.DefaultStartAddress,
                SensorRegisterCount = TorqueSensorRegisterParser.DefaultRegisterCount,
                RelayEnabled = _modbusVm.IsRelayEnabled,
                RelayModule = _modbusVm.BuildRelayModuleConfig(),
                DynamometerTorqueTable = _modbusVm.GetDynamometerTorqueTable(),
            };

            _engine = new TestSequenceEngine(
                _motor,
                _timings,
                _sdoSnapshotStore,
                _sdoTelemetryService,
                _modbusVm.IsModbusEnabled ? _modbus : null,
                _router,
                _canBus,
                _modbusVm.IsTorqueSensorEnabled ? _torqueTelemetryCache : null,
                _modbusVm.EnterWritePriorityScope,
                _sdo);
            _engine.StateChanged += OnEngineStateChanged;
            _engine.ThresholdExceeded += OnThresholdExceeded;
            _engine.LogMessage += OnEngineLog;
            _engine.Start(config);

            IsRunning = true;
            StateText = "运行中";
            ResetStatusSummaryFromConfig();
            _modbusVm.SetTestRunning(true);
            HasAlarm = false;
            AlarmText = "";
            StartTestCommand.NotifyCanExecuteChanged();
            StopTestCommand.NotifyCanExecuteChanged();
            ExportConfigCommand.NotifyCanExecuteChanged();
            ImportConfigCommand.NotifyCanExecuteChanged();
        }
        catch
        {
            AppendRunLog("启动失败。");
            _modbusVm.SetTestRunning(false);
            ReleaseWriteLease();
            throw;
        }
    }

    private bool CanStart() => !IsRunning && _motor is not null;

    private bool IsLoadSequenceEnabled()
        => _modbusVm.IsModbusEnabled
           && _modbusVm.IsDynamometerEnabled
           && _modbusVm.LoadSteps.Count > 0;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopTest()
    {
        AppendRunLog("收到停止请求。");
        if (_engine is null)
        {
            ReleaseWriteLease();
            IsRunning = false;
            StateText = "停止";
            ResetStatusSummaryFromConfig();
            _modbusVm.SetTestRunning(false);
            return;
        }

        _engine.Stop();
    }

    private bool CanStop() => IsRunning;

    public Task StopAsync()
    {
        if (IsRunning)
            StopTest();
        return Task.CompletedTask;
    }

    // ── 引擎事件回调 ─────────────────────────────────────────
    private void OnEngineStateChanged()
    {
        if (_engine is null) return;
        var e = _engine;

        _dispatcher.Invoke(() =>
        {
            CompletedLoops = e.CompletedLoops;
            TotalElapsedS = e.TotalElapsedS;

            switch (e.State)
            {
                case TestSequenceState.Running:
                    StateText = "运行中";
                    PhaseProgress = e.PhaseTotalS > 0 && !IsInfiniteDuration(e.PhaseTotalS)
                        ? e.PhaseElapsedS / e.PhaseTotalS
                        : 0;
                    UpdateStatusSummaryFromEngine(e);
                    if (SelectedMode == TestMode.Eeprom)
                        ProgressText = $"循环 {e.CompletedLoops}/{(EepromLoopCount == 0 ? "∞" : EepromLoopCount.ToString(CultureInfo.InvariantCulture))}";
                    else if (_modbusVm.IsDynamometerEnabled && e.CompletedLoops >= 0)
                        ProgressText = $"步骤 {e.CompletedLoops + 1}  {e.PhaseElapsedS:F1}s / {e.PhaseTotalS:F0}s";
                    else if (IsInfiniteDuration(e.PhaseTotalS))
                        ProgressText = $"已运行 {e.PhaseElapsedS / 3600.0:F3}h / 无限";
                    else
                        ProgressText = $"已运行 {e.PhaseElapsedS / 3600.0:F3}h / {e.PhaseTotalS / 3600.0:F3}h";
                    break;
                case TestSequenceState.Idle:
                    StateText = e.StopReason is TestSequenceStopReason.Exception or TestSequenceStopReason.ThresholdExceeded
                        ? "异常停止"
                        : "停止";
                    PhaseProgress = 0;
                    ProgressText = "";
                    AppendRunLog("测试流程已结束。");
                    IsRunning = false;
                    _modbusVm.SetTestRunning(false);
                    ReleaseWriteLease();
                    StartTestCommand.NotifyCanExecuteChanged();
                    StopTestCommand.NotifyCanExecuteChanged();
                    ExportConfigCommand.NotifyCanExecuteChanged();
                    ImportConfigCommand.NotifyCanExecuteChanged();
                    break;
            }
        });
    }

    private void OnThresholdExceeded(ThresholdViolation alarm)
    {
        _dispatcher.Invoke(() =>
        {
            HasAlarm = true;
            AlarmText = $"⚠️ {alarm.Message}";
            AppendRunLog($"阈值超限：{alarm.Message}");
            MessageBox.Show($"{alarm.Message}\n测试流程已停止。\n节点：0x{_nodeId:X2}", "阈值报警", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    private void OnEngineLog(string message)
        => _dispatcher.Invoke(() => AppendRunLog(message));

    // ── 辅助 ─────────────────────────────────────────────────

    private void UpdateStatusSummaryFromEngine(TestSequenceEngine engine)
    {
        if (SelectedMode == TestMode.Eeprom)
        {
            CurrentTaskDurationText = (Math.Max(0d, engine.PhaseElapsedS) / 3600.0).ToString("F3", CultureInfo.InvariantCulture);
            ProgressPrimaryLabel = "已完成循环";
            ProgressPrimaryValue = engine.CompletedLoops.ToString(CultureInfo.InvariantCulture);
            ProgressSecondaryLabel = "目标循环";
            ProgressSecondaryValue = EepromLoopCount == 0 ? "无限" : EepromLoopCount.ToString(CultureInfo.InvariantCulture);
            return;
        }

        var isInfinite = IsInfiniteDuration(engine.PhaseTotalS);
        var taskHours = isInfinite ? 0d : Math.Max(0d, engine.PhaseTotalS) / 3600.0;
        var elapsedHours = Math.Max(0d, engine.PhaseElapsedS) / 3600.0;
        var remainingHours = isInfinite ? 0d : Math.Max(0d, engine.PhaseTotalS - engine.PhaseElapsedS) / 3600.0;

        CurrentTaskDurationText = isInfinite ? "无限" : taskHours.ToString("F3", CultureInfo.InvariantCulture);

        if (IsLoadSequenceEnabled())
        {
            ProgressPrimaryLabel = "已完成步骤";
            ProgressPrimaryValue = engine.CompletedLoops.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            ProgressPrimaryLabel = "已完成时长(h)";
            ProgressPrimaryValue = elapsedHours.ToString("F3", CultureInfo.InvariantCulture);
        }

        ProgressSecondaryLabel = "未完成时长(h)";
        ProgressSecondaryValue = isInfinite ? "无限" : remainingHours.ToString("F3", CultureInfo.InvariantCulture);
    }

    private void ResetStatusSummaryFromConfig()
    {
        if (SelectedMode == TestMode.Eeprom)
        {
            CurrentTaskDurationText = "0.000";
            ProgressPrimaryLabel = "已完成循环";
            ProgressPrimaryValue = "0";
            ProgressSecondaryLabel = "目标循环";
            ProgressSecondaryValue = EepromLoopCount == 0 ? "无限" : EepromLoopCount.ToString(CultureInfo.InvariantCulture);
            return;
        }

        var taskHours = GetConfiguredCurrentTaskHours();
        var isInfinite = !IsLoadSequenceEnabled() && taskHours <= 0;
        CurrentTaskDurationText = isInfinite ? "无限" : taskHours.ToString("F3", CultureInfo.InvariantCulture);
        ProgressSecondaryLabel = "未完成时长(h)";
        ProgressSecondaryValue = isInfinite ? "无限" : taskHours.ToString("F3", CultureInfo.InvariantCulture);

        if (IsLoadSequenceEnabled())
        {
            ProgressPrimaryLabel = "已完成步骤";
            ProgressPrimaryValue = "0";
        }
        else
        {
            ProgressPrimaryLabel = "已完成时长(h)";
            ProgressPrimaryValue = "0.000";
        }
    }

    private double GetConfiguredCurrentTaskHours()
    {
        if (IsLoadSequenceEnabled())
        {
            var firstStep = _modbusVm.LoadSteps.FirstOrDefault();
            return firstStep is null ? 0d : Math.Max(0d, firstStep.DurationHours);
        }

        return RunDurationHours;
    }

    public string BuildCurrentRecordHeader()
    {
        var fields = GetSelectedRecordFields()
            .Concat(GetPowerCycleRecordFields())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return string.Join(",", TestDataRecorder.BuildHeaderColumns(fields, null,
            _modbusVm.IsModbusEnabled && _modbusVm.IsDynamometerEnabled && _modbusVm.LoadSteps.Count > 0));
    }

    private static bool IsInfiniteDuration(double phaseTotalS)
        => double.IsInfinity(phaseTotalS) || phaseTotalS >= TimeSpan.MaxValue.TotalSeconds / 2;

    // ── 配置导入/导出 ─────────────────────────────────────────

    /// <summary>导出/导入操作完成通知，参数为提示消息（null 表示失败）</summary>
    public event Action<string>? ConfigOperationCompleted;

    [RelayCommand(CanExecute = nameof(CanImportExport))]
    private void ExportConfig(string path)
    {
        try
        {
            var profile = BuildProfile();
            profile.SaveTo(path);
            ConfigOperationCompleted?.Invoke($"配置已导出到：{path}");
        }
        catch (Exception ex)
        {
            ConfigOperationCompleted?.Invoke($"导出失败：{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanImportExport))]
    private void ImportConfig(string path)
    {
        try
        {
            var profile = TestConfigProfile.LoadFrom(path);
            if (profile is null)
            {
                ConfigOperationCompleted?.Invoke("导入失败：文件不存在或格式错误");
                return;
            }
            ApplyProfile(profile);
            SaveSettings(); // 确保导入后立即持久化到当前节点文件
            ConfigOperationCompleted?.Invoke($"配置已从 {Path.GetFileName(path)} 导入成功");
        }
        catch (Exception ex)
        {
            ConfigOperationCompleted?.Invoke($"导入失败：{ex.Message}");
        }
    }

    private bool CanImportExport() => !IsRunning;

    private TestConfigProfile BuildProfile() => new()
    {
        ProfileName          = "test_config",
        CreatedAt            = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        Mode                 = SelectedMode,
        VelocityRpm          = VelocityRpm,
        ForwardSeconds       = ForwardSeconds,
        ReverseSeconds       = ReverseSeconds,
        VelStopMs            = VelStopMs,
        VelocityMotionMode   = VelocityMotionMode,
        VelocityAccelMs      = VelocityAccelMs,
        VelocityDecelMs      = VelocityDecelMs,
        PositionA            = PositionA,
        PositionB            = PositionB,
        PositionWindow       = PositionWindow,
        ProfileVelocity      = ProfileVelocity,
        AccelMs              = AccelMs,
        DecelMs              = DecelMs,
        TargetTorque         = TargetTorque,
        TorqueMaxSpeed       = TorqueMaxSpeed,
        TorqueRampMs         = TorqueRampMs,
        StopTimeS            = StopTimeS,
        RunDurationHours      = RunDurationHours,
        LoadSequenceCycles    = Math.Max(0, LoadSequenceCycles),
        EepromCsvPath      = EepromCsvPath,
        EepromLoopCount    = Math.Max(0, EepromLoopCount),
        EepromWriteParamsEnabled = EepromWriteParamsEnabled,
        EepromZeroTestEnabled = EepromZeroTestEnabled,
        EepromZeroTolerance = Math.Max(0, EepromZeroTolerance),
        EepromMoveVelocity = Math.Max(0, EepromMoveVelocity),
        EepromMoveDurationMs = Math.Max(0, EepromMoveDurationMs),
        CurrentThreshold     = CurrentThreshold,
        TorqueThreshold      = TorqueThreshold,
        CoilTemperatureThreshold = CoilTemperatureThreshold,
                ModuleTemperatureThreshold = ModuleTemperatureThreshold,
        VoltageMinThreshold  = VoltageMinThreshold,
        VoltageMaxThreshold  = VoltageMaxThreshold,
        CollectionTimeS      = CollectionTimeS,
        RecordFields         = GetSelectedRecordFields(),
        PowerCycleRecordFields = GetPowerCycleRecordFields(),
        PowerRecoverRetryCount = Math.Max(1, PowerRecoverRetryCount),
        ModbusEnabled        = _modbusVm.IsModbusEnabled,
        ModbusSlaveId        = _modbusVm.DynamometerSlaveId,
        LoadSteps            = _modbusVm.IsDynamometerEnabled ? [.. _modbusVm.LoadSteps] : [],
        DynamometerEnabled   = _modbusVm.IsDynamometerEnabled,
        SensorEnabled        = _modbusVm.IsTorqueSensorEnabled,
        DynamometerSlaveId   = _modbusVm.DynamometerSlaveId,
        SensorSlaveId        = _modbusVm.SensorSlaveId,
        DynamometerTorqueRegister = _modbusVm.DynamometerTorqueRegister,
        SensorStartRegister  = TorqueSensorRegisterParser.DefaultStartAddress,
        SensorRegisterCount  = TorqueSensorRegisterParser.DefaultRegisterCount,
    };

    private void ApplyProfile(TestConfig p)
    {
        SelectedMode         = p.Mode;
        VelocityRpm          = p.VelocityRpm;
        ForwardSeconds       = p.ForwardSeconds;
        ReverseSeconds       = p.ReverseSeconds;
        VelStopMs            = p.VelStopMs;
        VelocityMotionMode   = p.VelocityMotionMode;
        VelocityAccelMs      = p.VelocityAccelMs;
        VelocityDecelMs      = p.VelocityDecelMs;
        PositionA            = p.PositionA;
        PositionB            = p.PositionB;
        PositionWindow       = p.PositionWindow;
        ProfileVelocity      = p.ProfileVelocity;
        AccelMs              = p.AccelMs;
        DecelMs              = p.DecelMs;
        TargetTorque         = p.TargetTorque;
        TorqueMaxSpeed       = p.TorqueMaxSpeed;
        TorqueRampMs         = p.TorqueRampMs;
        StopTimeS            = p.StopTimeS;
        RunDurationHours      = p.RunDurationHours;
        LoadSequenceCycles    = Math.Max(0, p.LoadSequenceCycles);
        EepromCsvPath      = p.EepromCsvPath ?? "";
        EepromLoopCount    = Math.Max(0, p.EepromLoopCount);
        EepromWriteParamsEnabled = p.EepromWriteParamsEnabled;
        EepromZeroTestEnabled = p.EepromZeroTestEnabled;
        EepromZeroTolerance = Math.Max(0, p.EepromZeroTolerance);
        EepromMoveVelocity = Math.Max(0, p.EepromMoveVelocity);
        EepromMoveDurationMs = Math.Max(0, p.EepromMoveDurationMs);
        CurrentThreshold     = p.CurrentThreshold;
        TorqueThreshold      = p.TorqueThreshold;

        CoilTemperatureThreshold = p.CoilTemperatureThreshold;
        ModuleTemperatureThreshold = p.ModuleTemperatureThreshold;
        VoltageMinThreshold  = p.VoltageMinThreshold;
        VoltageMaxThreshold  = p.VoltageMaxThreshold;
        CollectionTimeS      = p.CollectionTimeS;
        ApplyRecordFieldSelection(p.RecordFields);
        ApplyPowerCycleFieldSelection(p.PowerCycleRecordFields);
        PowerRecoverRetryCount = Math.Max(1, p.PowerRecoverRetryCount);
        _modbusVm.ApplyFromTestConfig(p);
        ResetStatusSummaryFromConfig();
    }

    private void SaveSettings()
    {
        if (_testSequenceStore is null) return;
        var s = new TestSequenceSettings
        {
            Mode               = SelectedMode,
            VelocityRpm        = VelocityRpm,
            ForwardSeconds     = ForwardSeconds,
            ReverseSeconds     = ReverseSeconds,
            VelStopMs          = VelStopMs,
            VelocityMotionMode = VelocityMotionMode,
            VelocityAccelMs    = VelocityAccelMs,
            VelocityDecelMs    = VelocityDecelMs,
            PositionA          = PositionA,
            PositionB          = PositionB,
            PositionWindow     = PositionWindow,
            ProfileVelocity    = ProfileVelocity,
            AccelMs            = AccelMs,
            DecelMs            = DecelMs,
            TargetTorque       = TargetTorque,
            TorqueMaxSpeed     = TorqueMaxSpeed,
            TorqueRampMs       = TorqueRampMs,
            StopTimeS          = StopTimeS,
            RunDurationHours   = RunDurationHours,
            LoadSequenceCycles = Math.Max(0, LoadSequenceCycles),
            EepromCsvPath      = EepromCsvPath,
            EepromLoopCount    = Math.Max(0, EepromLoopCount),
            EepromWriteParamsEnabled = EepromWriteParamsEnabled,
            EepromZeroTestEnabled = EepromZeroTestEnabled,
            EepromZeroTolerance = Math.Max(0, EepromZeroTolerance),
            EepromMoveVelocity = Math.Max(0, EepromMoveVelocity),
            EepromMoveDurationMs = Math.Max(0, EepromMoveDurationMs),
            CurrentThreshold   = CurrentThreshold,
            TorqueThreshold    = TorqueThreshold,
            CoilTemperatureThreshold = CoilTemperatureThreshold,
            ModuleTemperatureThreshold = ModuleTemperatureThreshold,
            VoltageMinThreshold = VoltageMinThreshold,
            VoltageMaxThreshold = VoltageMaxThreshold,
            CollectionTimeS    = CollectionTimeS,
            RecordFilePath     = RecordFilePath,
            RecordFields       = GetSelectedRecordFields(),
            PowerCycleRecordFields = GetPowerCycleRecordFields(),
            PowerRecoverRetryCount = Math.Max(1, PowerRecoverRetryCount),
        };
        _testSequenceStore.Save(s);
    }

    private bool _suppressAutoSave;

    private void ScheduleSaveSettings()
    {
        if (_suppressAutoSave) return;
        _saveDebounceCts?.Cancel();
        _saveDebounceCts = new CancellationTokenSource();
        var token = _saveDebounceCts.Token;
        _ = Task.Delay(500, token).ContinueWith(_ =>
        {
            if (!token.IsCancellationRequested)
                _dispatcher.Invoke(SaveSettings);
        }, TaskContinuationOptions.NotOnCanceled);
    }

    private void InitializeRecordFields()
    {
        RecordFields.Clear();
        foreach (var field in TestDataRecorder.AllFields)
        {
            RecordFields.Add(new SequenceRecordFieldItem
            {
                FieldName = field,
                DisplayName = TestDataRecorder.FieldDisplayNames.TryGetValue(field, out var displayName) ? displayName : field,
                IsSelected = true,
                IsPowerCycleSelected = false,
            });
        }
    }

    private List<string> GetSelectedRecordFields() =>
        RecordFields.Where(f => f.IsSelected).Select(f => f.FieldName).ToList();

    private List<string> GetPowerCycleRecordFields() =>
        RecordFields.Where(f => f.IsPowerCycleSelected).Select(f => f.FieldName).ToList();

    private void ApplyRecordFieldSelection(IEnumerable<string>? selectedFields)
    {
        var selectedSet = selectedFields is null
            ? null
            : new HashSet<string>(selectedFields, StringComparer.OrdinalIgnoreCase);

        bool selectAll = selectedSet is null || selectedSet.Count == 0;
        foreach (var field in RecordFields)
            field.IsSelected = selectAll || selectedSet!.Contains(field.FieldName);
    }

    private void ApplyPowerCycleFieldSelection(IEnumerable<string>? selectedFields)
    {
        var selectedSet = selectedFields is null
            ? null
            : new HashSet<string>(selectedFields, StringComparer.OrdinalIgnoreCase);

        bool selectNone = selectedSet is null || selectedSet.Count == 0;
        foreach (var field in RecordFields)
            field.IsPowerCycleSelected = !selectNone && selectedSet!.Contains(field.FieldName);
    }

    private static double? ParseOptionalDouble(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private void DisposeEngine()
    {
        if (_engine is null) return;
        _engine.StateChanged -= OnEngineStateChanged;
        _engine.ThresholdExceeded -= OnThresholdExceeded;
        _engine.LogMessage -= OnEngineLog;
        _engine.Dispose();
        _engine = null;
        ReleaseWriteLease();
    }

    private void AppendRunLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var line = message;
        if (line.Length < 8 || line[2] != ':' || line[5] != ':')
            line = $"{DateTime.Now:HH:mm:ss.fff}  {line}";

        _runLogLines.Enqueue(line);
        while (_runLogLines.Count > MaxRunLogLines)
            _runLogLines.Dequeue();

        RunLog = string.Join(Environment.NewLine, _runLogLines);
    }

    [RelayCommand]
    private void ClearRunLog()
    {
        _runLogLines.Clear();
        RunLog = string.Empty;
    }

    private bool TryAcquireWrite(string owner, out IDisposable lease)
    {
        lease = null!;
        if (_broker.TryAcquire(_nodeId, NodeTaskKind.Write, owner, out var rawLease) && rawLease is not null)
        {
            lease = rawLease;
            return true;
        }

        var busyOwner = _broker.GetOwner(_nodeId, NodeTaskKind.Write);
        StateText = TaskLogger.FormatAcquireFailed(_nodeId, owner, NodeTaskKind.Write, busyOwner);
        return false;
    }

    private void ReleaseWriteLease()
    {
        _testLease?.Dispose();
        _testLease = null;
    }

    public void Dispose()
    {
        DisposeEngine();
        if (_motor is not null)
        {
            _motor.StateChanged -= OnMotorStateChangedFromDevice;
            (_motor as IDisposable)?.Dispose();
        }
        _modbusVm.SetTestRunning(false);
        ReleaseWriteLease();
    }
}
