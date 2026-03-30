using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.TestSequence;

namespace MotorTester.Wpf.ViewModels;

public partial class ModbusViewModel : ObservableObject, IDisposable
{
    private const int MaxOperationLogLines = 300;

    private readonly IModbusClient _modbus;
    private readonly IUiDispatcher _dispatcher;
    private readonly Queue<string> _operationLogLines = new();
    private bool _syncingCombinedEnable;

    [ObservableProperty] private bool _isModbusEnabled;
    [ObservableProperty] private bool _isDynamometerEnabled;
    [ObservableProperty] private bool _isTorqueSensorEnabled;
    [ObservableProperty] private byte _slaveId = 1;
    [ObservableProperty] private byte _dynamometerSlaveId = 1;
    [ObservableProperty] private byte _sensorSlaveId = 2;
    [ObservableProperty] private ushort _dynamometerTorqueRegister = TorqueSensorRegisterParser.DefaultTorqueSetRegister;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string _statusText = "未连接";
    [ObservableProperty] private bool _isTestRunning;
    [ObservableProperty] private bool _pauseSensorPollingDuringTest = true;

    [ObservableProperty] private string _readAddress = "";
    [ObservableProperty] private string _readCount = "";
    [ObservableProperty] private string _readResult = "";
    [ObservableProperty] private string _writeAddress = "";
    [ObservableProperty] private string _writeValue = "";
    [ObservableProperty] private int _manualTorqueValue;

    [ObservableProperty] private string _loadSequencePath = "";
    [ObservableProperty] private string _loadSequenceStatus = "未加载";
    [ObservableProperty] private string _recordRegistersInput = "";

    public ObservableCollection<LoadSequenceStep> LoadSteps { get; } = [];
    public bool IsDynamometerControlEditable => IsConnected && IsDynamometerEnabled && !IsTestRunning;
    public bool IsSensorReadable => IsConnected && IsTorqueSensorEnabled;

    public ushort SensorStartRegister => TorqueSensorRegisterParser.DefaultStartAddress;
    public ushort SensorRegisterCount => TorqueSensorRegisterParser.DefaultRegisterCount;
    public TorqueSensorRealtimeMonitor SensorMonitor { get; }

    public ModbusViewModel(
        IModbusClient modbus,
        IUiDispatcher dispatcher,
        TorqueSensorRealtimeMonitor sensorMonitor)
    {
        _modbus = modbus;
        _dispatcher = dispatcher;
        SensorMonitor = sensorMonitor;

        SlaveId = DynamometerSlaveId;
        ReadAddress = $"0x{SensorStartRegister:X4}";
        ReadCount = SensorRegisterCount.ToString();
        WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
        WriteValue = "0";
        ManualTorqueValue = 0;

        _syncingCombinedEnable = true;
        IsModbusEnabled = IsDynamometerEnabled || IsTorqueSensorEnabled;
        _syncingCombinedEnable = false;

        SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, SensorSlaveId);
        SensorMonitor.SetExternalPause(false);
        _modbus.StatusChanged += OnStatusChanged;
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
        const int maxAttempts = 3;
        Exception? lastError = null;

        var torque = (ushort)Math.Clamp(ManualTorqueValue, 0, 255);
        ManualTorqueValue = torque;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await _modbus.WriteRegisterAsync(
                    DynamometerSlaveId,
                    DynamometerTorqueRegister,
                    torque,
                    ModbusPriority.High,
                    CancellationToken.None);

                WriteAddress = $"0x{DynamometerTorqueRegister:X4}";
                WriteValue = torque.ToString();
                AppendOperationResult(attempt == 1
                    ? $"测功机扭矩写入成功: slave={DynamometerSlaveId}, reg=0x{DynamometerTorqueRegister:X4}, value={torque}"
                    : $"测功机扭矩写入成功(重试{attempt - 1}次): slave={DynamometerSlaveId}, reg=0x{DynamometerTorqueRegister:X4}, value={torque}");
                return;
            }
            catch (Exception ex) when (IsTransientModbusWriteError(ex) && attempt < maxAttempts)
            {
                lastError = ex;
                await Task.Delay(80 * attempt);
            }
            catch (Exception ex)
            {
                lastError = ex;
                break;
            }
        }

        AppendOperationResult($"测功机扭矩写入失败: {lastError?.Message ?? "未知错误"}");
    }

    [RelayCommand]
    private void LoadSequenceFile(string path)
    {
        try
        {
            var steps = LoadSequenceParser.ParseCsv(path);
            LoadSteps.Clear();
            foreach (var s in steps)
                LoadSteps.Add(s);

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
        SensorMonitor.SetExternalPause(running && PauseSensorPollingDuringTest);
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

        SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, SensorSlaveId);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    public List<ushort> GetRecordRegisters()
    {
        var result = new List<ushort>();
        foreach (var part in RecordRegistersInput.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                result.Add(ParseUshort(part.Trim()));
            }
            catch
            {
                // Ignore invalid user input item.
            }
        }

        return result;
    }

    partial void OnIsModbusEnabledChanged(bool value)
    {
        if (_syncingCombinedEnable)
        {
            if (!value && IsConnected)
                _modbus.Disconnect();
            RefreshCommandStates();
            UpdatePeripheralAvailability();
            return;
        }

        if (!value)
        {
            IsDynamometerEnabled = false;
            IsTorqueSensorEnabled = false;
            if (IsConnected)
                _modbus.Disconnect();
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
        SensorMonitor.SetConfiguration(value, SensorSlaveId);
        RefreshCommandStates();
        UpdatePeripheralAvailability();
    }

    partial void OnSensorSlaveIdChanged(byte value)
    {
        SensorMonitor.SetConfiguration(IsTorqueSensorEnabled, value);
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

    partial void OnPauseSensorPollingDuringTestChanged(bool value)
    {
        SensorMonitor.SetExternalPause(IsTestRunning && value);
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

    private bool CanReadWrite() => IsConnected;
    private bool CanWriteDynamometerTorque() => IsDynamometerControlEditable;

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
        ReadRegistersCommand.NotifyCanExecuteChanged();
        WriteRegisterCommand.NotifyCanExecuteChanged();
        WriteDynamometerTorqueCommand.NotifyCanExecuteChanged();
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

    private static bool IsTransientModbusWriteError(Exception ex)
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
        _modbus.StatusChanged -= OnStatusChanged;
        SensorMonitor.Dispose();
    }
}
