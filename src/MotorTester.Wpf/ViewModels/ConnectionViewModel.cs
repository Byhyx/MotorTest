using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public sealed class ManualModbusFunctionOption
{
    public byte FunctionCode { get; }
    public string Name { get; }
    public string Display => $"FC{FunctionCode:X2} {Name}";

    public ManualModbusFunctionOption(byte functionCode, string name)
    {
        FunctionCode = functionCode;
        Name = name;
    }
}

public partial class ConnectionViewModel : ObservableObject
{
    private const int MaxManualLogLines = 300;

    private readonly ICanBus _canBus;
    private readonly IModbusClient _modbus;
    private readonly CommunicationConnectService _connectService;
    private readonly CanBaudRateDetectionService _baudRateDetectionService;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<ConnectionViewModel> _logger;
    private readonly Queue<string> _manualOperationLines = new();

    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private BaudRate _selectedBaudRate = BaudRate.Baud500K;
    [ObservableProperty] private string _statusText = "Disconnected";
    [ObservableProperty] private bool _isConnected;

    [ObservableProperty] private string _modbusPortName = "";
    [ObservableProperty] private int _modbusBaudRate = 9600;
    [ObservableProperty] private bool _isModbusConnected;
    [ObservableProperty] private string _modbusStatusText = "Disconnected";
    [ObservableProperty] private long _modbusRxCount;
    [ObservableProperty] private long _modbusTxCount;

    [ObservableProperty] private ManualModbusFunctionOption? _selectedManualModbusFunction;
    [ObservableProperty] private string _manualModbusSlaveId = "1";
    [ObservableProperty] private string _manualModbusStartAddress = "0x0000";
    [ObservableProperty] private string _manualModbusQuantity = "1";
    [ObservableProperty] private string _manualModbusValue = "";
    [ObservableProperty] private string _manualModbusResult = "";
    [ObservableProperty] private string _manualModbusHint = "";
    [ObservableProperty] private bool _isRecordingManualModbusResult;
    [ObservableProperty] private string _manualModbusResultFilePath = "";
    private LogFileRecorder? _logRecorder;

    partial void OnIsRecordingManualModbusResultChanged(bool value)
    {
        if (value)
        {
            if (_logRecorder is not null)
                return;
            _logRecorder = new LogFileRecorder("通信设置日志", null, DateTime.Now);
            _logRecorder.FileChanged += OnManualModbusResultFileChanged;
            _logRecorder.SetBaseline(ManualModbusResult);
            OnManualModbusResultFileChanged(_logRecorder.Start());
        }
        else
        {
            StopLogRecorder();
        }
    }

    partial void OnManualModbusResultChanged(string value) => _logRecorder?.WriteDelta(value);

    private void OnManualModbusResultFileChanged(string path) => ManualModbusResultFilePath = path;

    private void StopLogRecorder()
    {
        if (_logRecorder is null)
            return;
        _logRecorder.FileChanged -= OnManualModbusResultFileChanged;
        _logRecorder.Dispose();
        _logRecorder = null;
        ManualModbusResultFilePath = string.Empty;
    }

    public BaudRate[] BaudRates { get; } = Enum.GetValues<BaudRate>();
    public UpdateCoordinator Update { get; }
    public int[] ModbusBaudRates { get; } = [9600, 19200, 38400, 57600, 115200];
    public ObservableCollection<string> AvailablePorts { get; } = [];
    public IReadOnlyList<ManualModbusFunctionOption> ManualModbusFunctionOptions { get; } = new List<ManualModbusFunctionOption>
    {
        new(0x01, "读线圈"),
        new(0x02, "读离散输入"),
        new(0x03, "读保持寄存器"),
        new(0x04, "读输入寄存器"),
        new(0x05, "写单线圈"),
        new(0x06, "写单寄存器"),
        new(0x0F, "写多线圈"),
        new(0x10, "写多寄存器")
    };

    public ConnectionViewModel(
        ICanBus canBus,
        IModbusClient modbus,
        CommunicationConnectService connectService,
        CanBaudRateDetectionService baudRateDetectionService,
        IUiDispatcher dispatcher,
        ILogger<ConnectionViewModel> logger,
        UpdateCoordinator update)
    {
        _canBus = canBus;
        _modbus = modbus;
        _connectService = connectService;
        _baudRateDetectionService = baudRateDetectionService;
        _dispatcher = dispatcher;
        _logger = logger;
        Update = update;

        var snapshot = _connectService.GetSnapshot();
        DeviceIndex = snapshot.DeviceIndex;
        Channel = snapshot.Channel;
        SelectedBaudRate = snapshot.BaudRate;
        ModbusPortName = snapshot.ModbusPortName;
        ModbusBaudRate = snapshot.ModbusBaudRate;

        _canBus.StatusChanged += OnStatusChanged;
        _modbus.StatusChanged += OnModbusStatusChanged;
        _modbus.TrafficStatsChanged += OnModbusTrafficStatsChanged;

        RefreshPorts();
        var initialStats = _modbus.TrafficStats;
        ModbusRxCount = initialStats.RxCount;
        ModbusTxCount = initialStats.TxCount;

        SelectedManualModbusFunction = ManualModbusFunctionOptions.FirstOrDefault(x => x.FunctionCode == 0x03);
        UpdateManualModbusHint();
        OnModbusStatusChanged(_modbus.Status);
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        try
        {
            StatusText = "Connecting...";
            await _connectService.ConnectCanAndSaveAsync(DeviceIndex, Channel, SelectedBaudRate);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CAN connection failed");
            StatusText = $"Connect failed: {ex.Message}";
            var reason = DescribeCanConnectError(ex);
            _dispatcher.Invoke(() => MessageBox.Show(
                $"CAN 通信连接失败。\n{reason}",
                "CAN 通信连接错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error));
        }
    }

    private static string DescribeCanConnectError(Exception ex)
    {
        var raw = ex.Message;
        var cause = raw switch
        {
            var m when m.Contains("VCI_OpenDevice", StringComparison.OrdinalIgnoreCase)
                => "打开 CAN 设备失败，请确认 USBCAN 设备已连接、驱动已安装，且设备索引/通道号正确。",
            var m when m.Contains("VCI_InitCAN", StringComparison.OrdinalIgnoreCase)
                => "初始化 CAN 通道失败，请确认通道号有效且设备未被其他程序占用。",
            var m when m.Contains("VCI_StartCAN", StringComparison.OrdinalIgnoreCase)
                => "启动 CAN 通道失败，请检查设备状态或重新插拔 USBCAN 后重试。",
            _ when ex is ArgumentOutOfRangeException
                => "波特率不受支持，请重新选择波特率。",
            _ => string.IsNullOrWhiteSpace(raw) ? "未知错误" : raw
        };

        return string.Equals(cause, raw, StringComparison.Ordinal)
            ? $"错误原因: {cause}"
            : $"错误原因: {cause}\n详细信息: {raw}";
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect()
    {
        _canBus.Close();
    }

    [RelayCommand]
    private void ImportConfig()
    {
        ImportConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void ExportConfig()
    {
        ExportConfigRequested?.Invoke();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        AvailablePorts.Clear();
        foreach (var port in _connectService.GetAvailablePorts())
            AvailablePorts.Add(port);
    }

    [RelayCommand(CanExecute = nameof(CanModbusConnect))]
    private async Task ModbusConnectAsync()
    {
        try
        {
            ModbusStatusText = "Connecting...";
            await _connectService.ConnectModbusAndSaveAsync(ModbusPortName, ModbusBaudRate);
        }
        catch (Exception ex)
        {
            ModbusStatusText = $"Connect failed: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModbusDisconnect))]
    private void ModbusDisconnect()
    {
        _modbus.Disconnect();
    }

    [RelayCommand]
    private void OpenCommunicationSettings()
    {
        var baudDetect = new CanBaudRateDetectViewModel(this, _connectService, _baudRateDetectionService);
        var window = new Views.CommunicationSettingsWindow(baudDetect)
        {
            Owner = System.Windows.Application.Current.MainWindow,
            DataContext = this
        };
        window.ShowDialog();
    }

    [RelayCommand]
    private void OpenFirmwareUpdate()
    {
        FirmwareUpdateRequested?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteManualModbus))]
    private async Task ExecuteManualModbusAsync()
    {
        try
        {
            if (SelectedManualModbusFunction is null)
                throw new InvalidOperationException("请先选择功能码。");

            var functionCode = SelectedManualModbusFunction.FunctionCode;
            var slaveId = ParseByte(ManualModbusSlaveId, "从站号");
            var startAddress = ParseUshort(ManualModbusStartAddress, "起始地址");

            switch (functionCode)
            {
                case 0x01:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 2000, "数量");
                    var values = await _modbus.ReadCoilsAsync(slaveId, startAddress, count);
                    AppendManualResult($"FC01 读取成功，slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    AppendManualResult(string.Join("  ", values.Select((v, i) => $"[0x{(startAddress + i):X4}] {(v ? 1 : 0)}")));
                    break;
                }
                case 0x02:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 2000, "数量");
                    var values = await _modbus.ReadDiscreteInputsAsync(slaveId, startAddress, count);
                    AppendManualResult($"FC02 读取成功，slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    AppendManualResult(string.Join("  ", values.Select((v, i) => $"[0x{(startAddress + i):X4}] {(v ? 1 : 0)}")));
                    break;
                }
                case 0x03:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 125, "数量");
                    var values = await _modbus.ReadHoldingRegistersAsync(slaveId, startAddress, count);
                    AppendManualResult($"FC03 读取成功，slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    AppendManualResult(string.Join("  ", values.Select((v, i) => $"[0x{(startAddress + i):X4}] {v} (0x{v:X4})")));
                    break;
                }
                case 0x04:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 125, "数量");
                    var values = await _modbus.ReadInputRegistersAsync(slaveId, startAddress, count);
                    AppendManualResult($"FC04 读取成功，slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    AppendManualResult(string.Join("  ", values.Select((v, i) => $"[0x{(startAddress + i):X4}] {v} (0x{v:X4})")));
                    break;
                }
                case 0x05:
                {
                    _ = ParseCount(ManualModbusQuantity, 1, 1, "数量");
                    var value = ParseSingleBool(ManualModbusValue);
                    await _modbus.WriteCoilAsync(slaveId, startAddress, value);
                    AppendManualResult($"FC05 写入成功: slave={slaveId}, addr=0x{startAddress:X4}, value={(value ? 1 : 0)}");
                    break;
                }
                case 0x06:
                {
                    _ = ParseCount(ManualModbusQuantity, 1, 1, "数量");
                    var value = ParseSingleUshort(ManualModbusValue);
                    await _modbus.WriteRegisterAsync(slaveId, startAddress, value);
                    AppendManualResult($"FC06 写入成功: slave={slaveId}, addr=0x{startAddress:X4}, value={value} (0x{value:X4})");
                    break;
                }
                case 0x0F:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 1968, "数量");
                    var values = ParseBoolArray(ManualModbusValue, count);
                    await _modbus.WriteCoilsAsync(slaveId, startAddress, values);
                    AppendManualResult($"FC0F 写入成功: slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    break;
                }
                case 0x10:
                {
                    var count = ParseCount(ManualModbusQuantity, 1, 123, "数量");
                    var values = ParseUshortArray(ManualModbusValue, count);
                    await _modbus.WriteRegistersAsync(slaveId, startAddress, values);
                    AppendManualResult($"FC10 写入成功: slave={slaveId}, start=0x{startAddress:X4}, count={count}");
                    break;
                }
                default:
                    throw new NotSupportedException($"不支持的功能码: 0x{functionCode:X2}");
            }
        }
        catch (Exception ex)
        {
            AppendManualResult($"错误: {ex.Message}");
        }
    }

    public event Action? ImportConfigRequested;
    public event Action? ExportConfigRequested;
    public event Action? FirmwareUpdateRequested;

    private bool CanConnect() => !IsConnected;
    private bool CanDisconnect() => IsConnected;
    private bool CanModbusConnect() => !IsModbusConnected;
    private bool CanModbusDisconnect() => IsModbusConnected;
    private bool CanExecuteManualModbus() => IsModbusConnected && SelectedManualModbusFunction is not null;

    private void OnStatusChanged(CanBusStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsConnected = status == CanBusStatus.Connected;
            StatusText  = status switch
            {
                CanBusStatus.Connected    => $"已连接 设备号{DeviceIndex} 通道号{Channel} {SelectedBaudRate}",
                CanBusStatus.Disconnected => "未连接",
                CanBusStatus.Error        => "通信错误",
                _                         => "未知状态"
            };
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnModbusStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsModbusConnected = status == ModbusConnectionStatus.Connected;
            var cfg = _modbus.CurrentConfig;
            ModbusStatusText = status switch
            {
                ModbusConnectionStatus.Connected => cfg != null ? $"已连接 {cfg.PortName}" : "已连接",
                ModbusConnectionStatus.Disconnected => "未连接",
                ModbusConnectionStatus.Error => "连接错误",
                _ => "Unknown status"
            };
            ModbusConnectCommand.NotifyCanExecuteChanged();
            ModbusDisconnectCommand.NotifyCanExecuteChanged();
            ExecuteManualModbusCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnModbusTrafficStatsChanged(ModbusTrafficStats stats)
    {
        _dispatcher.Invoke(() =>
        {
            ModbusRxCount = stats.RxCount;
            ModbusTxCount = stats.TxCount;
        });
    }

    partial void OnSelectedManualModbusFunctionChanged(ManualModbusFunctionOption? value)
    {
        UpdateManualModbusHint();
        ExecuteManualModbusCommand.NotifyCanExecuteChanged();
    }

    private void UpdateManualModbusHint()
    {
        ManualModbusHint = SelectedManualModbusFunction?.FunctionCode switch
        {
            0x01 => "FC01 读线圈：填写从站号、起始地址、数量。",
            0x02 => "FC02 读离散输入：填写从站号、起始地址、数量。",
            0x03 => "FC03 读保持寄存器：填写从站号、起始地址、数量。",
            0x04 => "FC04 读输入寄存器：填写从站号、起始地址、数量。",
            0x05 => "FC05 写单线圈：数量固定为1，值填写 0/1 或 false/true。",
            0x06 => "FC06 写单寄存器：数量固定为1，值填写一个 0~65535 或 0xHHHH。",
            0x0F => "FC0F 写多线圈：数量与值列表对应，值用空格/逗号分隔，如 1,0,1。",
            0x10 => "FC10 写多寄存器：数量与值列表对应，值用空格/逗号分隔，如 10,0x20,30。",
            _ => string.Empty
        };
    }

    private void AppendManualResult(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _manualOperationLines.Enqueue(line);
        while (_manualOperationLines.Count > MaxManualLogLines)
            _manualOperationLines.Dequeue();
        ManualModbusResult = string.Join(Environment.NewLine, _manualOperationLines);
    }

    private static byte ParseByte(string text, string fieldName)
    {
        var value = ParseUshort(text, fieldName);
        if (value == 0 || value > 247)
            throw new ArgumentOutOfRangeException(fieldName, $"{fieldName}范围应为 1~247。");
        return (byte)value;
    }

    private static ushort ParseCount(string text, ushort min, ushort max, string fieldName)
    {
        var value = ParseUshort(text, fieldName);
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(fieldName, $"{fieldName}范围应为 {min}~{max}。");
        return value;
    }

    private static ushort ParseUshort(string text, string fieldName)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new FormatException($"{fieldName}不能为空。");

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (ushort.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexValue))
                return hexValue;
            throw new FormatException($"{fieldName}格式错误：{text}");
        }

        if (ushort.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decValue))
            return decValue;
        throw new FormatException($"{fieldName}格式错误：{text}");
    }

    private static bool ParseSingleBool(string rawValues)
    {
        var tokens = SplitValueTokens(rawValues);
        if (tokens.Length != 1)
            throw new FormatException("值需要填写 1 个线圈值。");
        return ParseBoolToken(tokens[0]);
    }

    private static ushort ParseSingleUshort(string rawValues)
    {
        var tokens = SplitValueTokens(rawValues);
        if (tokens.Length != 1)
            throw new FormatException("值需要填写 1 个寄存器值。");
        return ParseUshort(tokens[0], "值");
    }

    private static bool[] ParseBoolArray(string rawValues, ushort count)
    {
        var tokens = SplitValueTokens(rawValues);
        if (tokens.Length == 0)
            throw new FormatException("值不能为空。");

        if (tokens.Length == 1 && count > 1)
            return Enumerable.Repeat(ParseBoolToken(tokens[0]), (int)count).ToArray();

        if (tokens.Length != count)
            throw new FormatException($"值数量({tokens.Length})与数量({count})不一致。");

        return tokens.Select(ParseBoolToken).ToArray();
    }

    private static ushort[] ParseUshortArray(string rawValues, ushort count)
    {
        var tokens = SplitValueTokens(rawValues);
        if (tokens.Length == 0)
            throw new FormatException("值不能为空。");

        if (tokens.Length == 1 && count > 1)
        {
            var value = ParseUshort(tokens[0], "值");
            return Enumerable.Repeat(value, (int)count).ToArray();
        }

        if (tokens.Length != count)
            throw new FormatException($"值数量({tokens.Length})与数量({count})不一致。");

        return tokens.Select(token => ParseUshort(token, "值")).ToArray();
    }

    private static string[] SplitValueTokens(string rawValues)
    {
        return (rawValues ?? string.Empty)
            .Split([' ', ',', ';', '|', '\t', '\r', '\n', '，', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool ParseBoolToken(string token)
    {
        return token.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "yes" or "y" or "开" => true,
            "0" or "false" or "off" or "no" or "n" or "关" => false,
            _ => throw new FormatException($"无法识别线圈值：{token}")
        };
    }
}
