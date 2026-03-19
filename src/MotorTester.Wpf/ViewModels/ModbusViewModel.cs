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
    private readonly IModbusClient  _modbus;
    private readonly IUiDispatcher  _dispatcher;

    // ── 连接配置 ────────────────────────────────────────────
    [ObservableProperty] private bool   _isModbusEnabled;  // 总开关，勾选后才能操作
    [ObservableProperty] private string _portName    = "";
    [ObservableProperty] private int    _baudRate    = 9600;
    [ObservableProperty] private byte   _slaveId     = 1;
    [ObservableProperty] private bool   _isConnected;
    [ObservableProperty] private string _statusText  = "未连接";

    public int[] BaudRates { get; } = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];

    // ── 手动读写 ────────────────────────────────────────────
    [ObservableProperty] private string _readAddress  = "";
    [ObservableProperty] private string _readCount    = "";
    [ObservableProperty] private string _readResult   = "";
    [ObservableProperty] private string _writeAddress = "";
    [ObservableProperty] private string _writeValue   = "";

    // ── 负载序列 ────────────────────────────────────────────
    [ObservableProperty] private string _loadSequencePath = "";
    [ObservableProperty] private string _loadSequenceStatus = "未加载";

    public ObservableCollection<LoadSequenceStep> LoadSteps { get; } = [];

    // ── 记录寄存器（采集时同步读取写入 CSV）──────────────────
    [ObservableProperty] private string _recordRegistersInput = "";  // 逗号分隔，如 "0x0100,0x0101"

    public ModbusViewModel(IModbusClient modbus, IUiDispatcher dispatcher, ISettingsService settings)
    {
        _modbus     = modbus;
        _dispatcher = dispatcher;

        var cfg = settings.Current.PowerCycle;
        PortName = cfg.ModbusPortName;
        BaudRate = cfg.ModbusBaudRate;
        SlaveId = settings.Current.TestSequence.ModbusSlaveId;
        ReadAddress = "0x0100";
        ReadCount = "1";
        WriteAddress = "0x0100";
        WriteValue = "0";

        _modbus.StatusChanged += OnStatusChanged;
    }

    // ── 连接命令 ────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private void Connect()
    {
        try
        {
            _modbus.Connect(new ModbusConfig
            {
                PortName  = PortName,
                BaudRate  = BaudRate,
                DefaultSlaveId = SlaveId
            });
        }
        catch (Exception ex)
        {
            StatusText = $"连接失败: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect() => _modbus.Disconnect();

    private bool CanConnect()    => IsModbusEnabled && !IsConnected;
    private bool CanDisconnect() => IsModbusEnabled && IsConnected;
    private bool CanReadWrite()  => IsModbusEnabled && IsConnected;

    partial void OnIsModbusEnabledChanged(bool value)
    {
        // 未启用时自动断开
        if (!value && IsConnected) _modbus.Disconnect();
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        ReadRegistersCommand.NotifyCanExecuteChanged();
        WriteRegisterCommand.NotifyCanExecuteChanged();
    }

    // ── 手动读取 ────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanReadWrite))]
    private async Task ReadRegistersAsync()
    {
        try
        {
            var addr  = ParseUshort(ReadAddress);
            var count = ushort.Parse(ReadCount);
            var vals  = await _modbus.ReadHoldingRegistersAsync(SlaveId, addr, count);
            ReadResult = string.Join("  ", vals.Select((v, i) =>
                $"[0x{(addr + i):X4}] {v} (0x{v:X4})"));
        }
        catch (Exception ex)
        {
            ReadResult = $"错误: {ex.Message}";
        }
    }

    // ── 手动写入 ────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanReadWrite))]
    private async Task WriteRegisterAsync()
    {
        try
        {
            var addr  = ParseUshort(WriteAddress);
            var value = ParseUshort(WriteValue);
            await _modbus.WriteRegisterAsync(SlaveId, addr, value);
            ReadResult = $"写入成功: [0x{addr:X4}] = {value}";
        }
        catch (Exception ex)
        {
            ReadResult = $"错误: {ex.Message}";
        }
    }

    // ── 负载序列文件 ────────────────────────────────────────

    [RelayCommand]
    private void LoadSequenceFile(string path)
    {
        try
        {
            var steps = LoadSequenceParser.ParseCsv(path);
            LoadSteps.Clear();
            foreach (var s in steps) LoadSteps.Add(s);
            LoadSequencePath   = path;
            LoadSequenceStatus = $"已加载 {steps.Count} 个步骤：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            LoadSequenceStatus = $"加载失败: {ex.Message}";
        }
    }

    /// <summary>解析记录寄存器地址列表（逗号分隔）</summary>
    public List<ushort> GetRecordRegisters()
    {
        var result = new List<ushort>();
        foreach (var part in RecordRegistersInput.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            try { result.Add(ParseUshort(part.Trim())); } catch { }
        }
        return result;
    }

    private void OnStatusChanged(ModbusConnectionStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsConnected = status == ModbusConnectionStatus.Connected;
            var cfg = _modbus.CurrentConfig;
            StatusText  = status switch
            {
                ModbusConnectionStatus.Connected    => cfg != null ? $"已连接 {cfg.PortName} {cfg.BaudRate}bps" : "已连接",
                ModbusConnectionStatus.Disconnected => "未连接",
                ModbusConnectionStatus.Error        => "连接错误",
                _                                   => "未知"
            };
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
            ReadRegistersCommand.NotifyCanExecuteChanged();
            WriteRegisterCommand.NotifyCanExecuteChanged();
        });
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
