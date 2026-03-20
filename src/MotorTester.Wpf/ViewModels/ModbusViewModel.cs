using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;
using MotorTester.Core.TestSequence;

namespace MotorTester.Wpf.ViewModels;

public partial class ModbusViewModel : ObservableObject, IDisposable
{
    private readonly IModbusClient _modbus;
    private readonly IUiDispatcher _dispatcher;
    private bool _syncingCombinedEnable;

    [ObservableProperty] private bool _isModbusEnabled;
    [ObservableProperty] private bool _isDynamometerEnabled;
    [ObservableProperty] private bool _isTorqueSensorEnabled;
    [ObservableProperty] private string _portName = "";
    [ObservableProperty] private int _baudRate = 9600;
    [ObservableProperty] private byte _slaveId = 1;
    [ObservableProperty] private byte _dynamometerSlaveId = 1;
    [ObservableProperty] private byte _sensorSlaveId = 2;
    [ObservableProperty] private ushort _dynamometerTorqueRegister = TorqueSensorRegisterParser.DefaultTorqueSetRegister;
    [ObservableProperty] private ushort _sensorStartRegister = TorqueSensorRegisterParser.DefaultStartAddress;
    [ObservableProperty] private ushort _sensorRegisterCount = TorqueSensorRegisterParser.DefaultRegisterCount;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = "未连接";
    [ObservableProperty] private bool _isTestRunning;

    [ObservableProperty] private string _readAddress = "";
    [ObservableProperty] private string _readCount = "";
    [ObservableProperty] private string _readResult = "";
    [ObservableProperty] private string _writeAddress = "";
    [ObservableProperty] private string _writeValue = "";
    [ObservableProperty] private int _manualTorqueValue;

    [ObservableProperty] private string _loadSequencePath = "";
    [ObservableProperty] private string _loadSequenceStatus = "未加载";
    [ObservableProperty] private string _recordRegistersInput = "";

    [ObservableProperty] private double _sensorTorque;
    [ObservableProperty] private double _sensorSpeed;
    [ObservableProperty] private double _sensorPower;
    [ObservableProperty] private string _sensorFeedbackText = "未读取";

    public ObservableCollection<LoadSequenceStep> LoadSteps { get; } = [];
    public int[] BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    public bool IsDynamometerControlEditable => IsConnected && IsDynamometerEnabled && !IsTestRunning;
    public bool IsSensorReadable => IsConnected && IsTorqueSensorEnabled;

    public ModbusViewModel(IModbusClient modbus, IUiDispatcher dispatcher, ISettingsService settings)
    {
        _modbus = modbus;
        _dispatcher = dispatcher;

        var pcCfg = settings.Current.PowerCycle;
        var tsCfg = settings.Current.TestSequence;

        PortName = pcCfg.ModbusPortName;
        BaudRate = pcCfg.ModbusBaudRate;
        IsDynamometerEnabled = tsCfg.DynamometerEnabled;
        IsTorqueSensorEnabled = tsCfg.SensorEnabled;
        if (!IsDynamometerEnabled && !IsTorqueSensorEnabled && tsCfg.ModbusEnabled)
            IsDynamometerEnabled = true;

        DynamometerSlaveId = tsCfg.DynamometerSlaveId != 0
            ? tsCfg.DynamometerSlaveId
            : tsCfg.ModbusSlaveId == 0 ? (byte)1 : tsCfg.ModbusSlaveId;
        SensorSlaveId = tsCfg.SensorSlaveId == 0 ? (byte)2 : tsCfg.SensorSlaveId;

        DynamometerTorqueRegister = tsCfg.DynamometerTorqueRegister == 0
            ? TorqueSensorRegisterParser.DefaultTorqueSetRegister
            : tsCfg.DynamometerTorqueRegister;
        SensorStartRegister = tsCfg.SensorStartRegister;
        SensorRegisterCount = tsCfg.SensorRegisterCount == 0
            ? TorqueSensorRegisterParser.DefaultRegisterCount
            : tsCfg.SensorRegisterCount;

        SlaveId = DynamometerSlaveId;
        ReadAddress = $"0x{SensorStartRegister:X4}";
        ReadCount = SensorRegisterCount.ToString();
        WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
        WriteValue = "0";
        ManualTorqueValue = 0;

        if (tsCfg.ModbusRecordRegisters.Count > 0)
            RecordRegistersInput = string.Join(",", tsCfg.ModbusRecordRegisters.Select(r => $"0x{r:X4}"));

        _syncingCombinedEnable = true;
        IsModbusEnabled = IsDynamometerEnabled || IsTorqueSensorEnabled;
        _syncingCombinedEnable = false;

        _modbus.StatusChanged += OnStatusChanged;
        UpdatePeripheralAvailability();
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private void Connect()
    {
        try
        {
            _modbus.Connect(new ModbusConfig
            {
                PortName = PortName,
                BaudRate = BaudRate,
                DefaultSlaveId = DynamometerSlaveId
            });
        }
        catch (Exception ex)
        {
            StatusText = $"连接失败: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect() => _modbus.Disconnect();

    [RelayCommand(CanExecute = nameof(CanReadWrite))]
    private async Task ReadRegistersAsync()
    {
        try
        {
            var addr = ParseUshort(ReadAddress);
            var count = ushort.Parse(ReadCount);
            var vals = await _modbus.ReadHoldingRegistersAsync(SlaveId, addr, count);
            ReadResult = string.Join("  ", vals.Select((v, i) => $"[0x{(addr + i):X4}] {v} (0x{v:X4})"));
        }
        catch (Exception ex)
        {
            ReadResult = $"错误: {ex.Message}";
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
            ReadResult = $"写入成功: [0x{addr:X4}] = {value}";
        }
        catch (Exception ex)
        {
            ReadResult = $"错误: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanWriteDynamometerTorque))]
    private async Task WriteDynamometerTorqueAsync()
    {
        try
        {
            var torque = (ushort)Math.Clamp(ManualTorqueValue, 0, 255);
            ManualTorqueValue = torque;
            await _modbus.WriteRegisterAsync(DynamometerSlaveId, DynamometerTorqueRegister, torque);
            WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
            WriteValue = torque.ToString();
            ReadResult = $"测功机扭矩写入成功: slave={DynamometerSlaveId}, reg=0x{DynamometerTorqueRegister:X4}, value={torque}";
        }
        catch (Exception ex)
        {
            ReadResult = $"测功机扭矩写入失败: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanReadSensorTelemetry))]
    private async Task ReadSensorTelemetryAsync()
    {
        try
        {
            var count = SensorRegisterCount > 0 ? SensorRegisterCount : TorqueSensorRegisterParser.DefaultRegisterCount;
            var vals = await _modbus.ReadHoldingRegistersAsync(SensorSlaveId, SensorStartRegister, count);
            var telemetry = TorqueSensorRegisterParser.Parse(vals);
            SensorTorque = telemetry.Torque;
            SensorSpeed = telemetry.Speed;
            SensorPower = telemetry.Power;
            SensorFeedbackText = $"读取成功: slave={SensorSlaveId}, start=0x{SensorStartRegister:X4}, count={count}";
        }
        catch (Exception ex)
        {
            SensorFeedbackText = $"读取失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private void LoadSequenceFile(string path)
    {
        try
        {
            var steps = LoadSequenceParser.ParseCsv(path);
            LoadSteps.Clear();
            foreach (var s in steps) LoadSteps.Add(s);
            LoadSequencePath = path;
            LoadSequenceStatus = $"已加载 {steps.Count} 个步骤: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            LoadSequenceStatus = $"加载失败: {ex.Message}";
        }
    }

    public void SetTestRunning(bool running)
    {
        IsTestRunning = running;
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
            ? config.ModbusSlaveId == 0 ? (byte)1 : config.ModbusSlaveId
            : config.DynamometerSlaveId;
        SensorSlaveId = config.SensorSlaveId == 0 ? (byte)2 : config.SensorSlaveId;
        DynamometerTorqueRegister = config.DynamometerTorqueRegister == 0
            ? TorqueSensorRegisterParser.DefaultTorqueSetRegister
            : config.DynamometerTorqueRegister;
        SensorStartRegister = config.SensorStartRegister;
        SensorRegisterCount = config.SensorRegisterCount == 0
            ? TorqueSensorRegisterParser.DefaultRegisterCount
            : config.SensorRegisterCount;

        LoadSteps.Clear();
        foreach (var step in config.LoadSteps)
            LoadSteps.Add(step);
        LoadSequenceStatus = LoadSteps.Count > 0 ? $"已加载 {LoadSteps.Count} 个步骤" : "未加载";

        RecordRegistersInput = config.ModbusRecordRegisters.Count > 0
            ? string.Join(",", config.ModbusRecordRegisters.Select(r => $"0x{r:X4}"))
            : "";

        _syncingCombinedEnable = true;
        IsModbusEnabled = IsDynamometerEnabled || IsTorqueSensorEnabled;
        _syncingCombinedEnable = false;

        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    public List<ushort> GetRecordRegisters()
    {
        var result = new List<ushort>();
        foreach (var part in RecordRegistersInput.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            try { result.Add(ParseUshort(part.Trim())); } catch { }
        }
        return result;
    }

    partial void OnIsModbusEnabledChanged(bool value)
    {
        if (_syncingCombinedEnable)
        {
            if (!value && IsConnected) _modbus.Disconnect();
            RefreshCommandStates();
            UpdatePeripheralAvailability();
            return;
        }

        if (!value)
        {
            IsDynamometerEnabled = false;
            IsTorqueSensorEnabled = false;
            if (IsConnected) _modbus.Disconnect();
        }
        else if (!IsDynamometerEnabled && !IsTorqueSensorEnabled)
        {
            IsDynamometerEnabled = true;
        }

        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    partial void OnIsDynamometerEnabledChanged(bool value)
    {
        SyncCombinedEnable();
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    partial void OnIsTorqueSensorEnabledChanged(bool value)
    {
        SyncCombinedEnable();
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    partial void OnManualTorqueValueChanged(int value)
    {
        var clamped = Math.Clamp(value, 0, 255);
        if (clamped != value)
        {
            ManualTorqueValue = clamped;
            return;
        }
        WriteValue = clamped.ToString();
    }

    private void SyncCombinedEnable()
    {
        var combined = IsDynamometerEnabled || IsTorqueSensorEnabled;
        if (IsModbusEnabled == combined)
            return;

        _syncingCombinedEnable = true;
        IsModbusEnabled = combined;
        _syncingCombinedEnable = false;
    }

    private bool CanConnect() => IsModbusEnabled && !IsConnected;
    private bool CanDisconnect() => IsConnected;
    private bool CanReadWrite() => IsConnected;
    private bool CanWriteDynamometerTorque() => IsDynamometerControlEditable;
    private bool CanReadSensorTelemetry() => IsSensorReadable;

    private void OnStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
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
            RefreshCommandStates();
            UpdatePeripheralAvailability();
        });
    }

    private void RefreshCommandStates()
    {
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        ReadRegistersCommand.NotifyCanExecuteChanged();
        WriteRegisterCommand.NotifyCanExecuteChanged();
        WriteDynamometerTorqueCommand.NotifyCanExecuteChanged();
        ReadSensorTelemetryCommand.NotifyCanExecuteChanged();
    }

    private void UpdatePeripheralAvailability()
    {
        OnPropertyChanged(nameof(IsDynamometerControlEditable));
        OnPropertyChanged(nameof(IsSensorReadable));
    }

    private static ushort ParseUshort(string s)
    {
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.Parse(s[2..], System.Globalization.NumberStyles.HexNumber);
        return ushort.Parse(s);
    }

    public void Dispose() => _modbus.StatusChanged -= OnStatusChanged;
}
