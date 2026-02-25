using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.ViewModels;

public partial class MotorControlViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly IUiDispatcher _dispatcher;
    private IMotorController? _motor;

    // ── 节点配置 ────────────────────────────────────────────
    [ObservableProperty] private string _nodeIdInput  = "1";
    [ObservableProperty] private string _activeNodeId = "未连接";

    // ── CIA402 状态 ──────────────────────────────────────────
    [ObservableProperty] private string _stateText  = "Unknown";
    [ObservableProperty] private string _stateColor = "#888888";
    [ObservableProperty] private string _statusWordText = "0x0000";

    // ── TPDO1：速度 / 绝对位置 / 转矩 ───────────────────────
    [ObservableProperty] private short _actualVelocity;
    [ObservableProperty] private int   _absolutePosition;
    [ObservableProperty] private short _actualTorque;

    // ── TPDO2：电流 / 母线电压 / 报警码 ─────────────────────
    [ObservableProperty] private string _actualCurrentText  = "0.0";
    [ObservableProperty] private ushort _busVoltage;
    [ObservableProperty] private string _alarmCodeText = "无";

    // ── TPDO3：温度 / 第二编码器 ─────────────────────────────
    [ObservableProperty] private ushort _coilTemperature;
    [ObservableProperty] private ushort _moduleTemperature;
    [ObservableProperty] private uint   _encoder2Position;

    // ── TPDO4：模式显示 / 用户位置 ──────────────────────────
    [ObservableProperty] private string _actualModeText = "-";
    [ObservableProperty] private int    _userPosition;

    // ── 控制输入：速度模式 ───────────────────────────────────
    [ObservableProperty] private string _targetVelocity = "100";
    [ObservableProperty] private KeyValuePair<Cia402Mode, string> _selectedMode;

    // ── 控制输入：位置往复模式 ───────────────────────────────
    [ObservableProperty] private string _positionA      = "10000";
    [ObservableProperty] private string _positionB      = "-10000";
    [ObservableProperty] private string _positionWindow = "50";
    [ObservableProperty] private string _loopCount      = "0";
    [ObservableProperty] private bool   _isCycleRunning;
    private PositionCycleEngine? _cycleEngine;

    // ── 控制输入：力矩模式 ───────────────────────────────────
    [ObservableProperty] private string _targetTorque = "500";
    [ObservableProperty] private string _maxSpeedRpm  = "1000";
    [ObservableProperty] private string _accelMs      = "200";

    // ── 操作日志 ────────────────────────────────────────────
    [ObservableProperty] private string _log = "";

    public IReadOnlyList<KeyValuePair<Cia402Mode, string>> AvailableModes { get; } =
    [
        new(Cia402Mode.ProfileVelocity,  "速度模式 (Profile Velocity)"),
        new(Cia402Mode.Velocity,         "速度模式 (Velocity)"),
        new(Cia402Mode.ProfilePosition,  "位置模式 (Profile Position)"),
        new(Cia402Mode.ProfileTorque,    "转矩模式 (Profile Torque)"),
        new(Cia402Mode.Homing,           "回零模式 (Homing)"),
        new(Cia402Mode.CyclicSyncVel,    "周期同步速度 (CSV)"),
        new(Cia402Mode.CyclicSyncPos,    "周期同步位置 (CSP)"),
        new(Cia402Mode.CyclicSyncTorque, "周期同步转矩 (CST)"),
    ];

    public MotorControlViewModel(IMotorControllerFactory factory, IUiDispatcher dispatcher)
    {
        _factory    = factory;
        _dispatcher = dispatcher;
        _selectedMode = AvailableModes[0];
        ApplyNodeId();
    }

    // ── 节点切换 ────────────────────────────────────────────

    [RelayCommand]
    private void ApplyNodeId()
    {
        byte nodeId;
        var input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out nodeId)
            : byte.TryParse(input, out nodeId);

        if (!ok || nodeId == 0) { AppendLog("节点 ID 无效（范围 1~127）"); return; }

        if (_motor is not null)
        {
            _motor.StateChanged -= OnStateChanged;
            _motor.DataUpdated  -= OnDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }

        _motor = _factory.Create(nodeId);
        _motor.StateChanged += OnStateChanged;
        _motor.DataUpdated  += OnDataUpdated;

        ResetDisplay();
        ActiveNodeId = $"节点 0x{nodeId:X2}";
        AppendLog($"已切换到节点 0x{nodeId:X2}，请点击「配置 TPDO」后再操作");
    }

    // ── TPDO 配置 ────────────────────────────────────────────

    [RelayCommand]
    private async Task ConfigureTpdoAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog("正在配置 TPDO 映射...");
        bool ok = await _motor.ConfigureTpdoAsync();
        AppendLog(ok ? "TPDO 配置完成，实时数据将自动更新" : "TPDO 配置失败，请检查节点状态");
    }

    // ── 状态机命令 ──────────────────────────────────────────

    [RelayCommand]
    private async Task EnableAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog("正在使能...");
        AppendLog(await _motor.EnableAsync() ? "使能成功" : "使能失败");
    }

    [RelayCommand]
    private async Task DisableAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog("正在去使能...");
        AppendLog(await _motor.DisableAsync() ? "去使能成功" : "去使能失败");
    }

    [RelayCommand]
    private async Task FaultResetAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog("故障复位...");
        AppendLog(await _motor.FaultResetAsync() ? "复位成功" : "复位失败");
    }

    [RelayCommand]
    private async Task QuickStopAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog("快速停止...");
        AppendLog(await _motor.QuickStopAsync() ? "快速停止已发送" : "快速停止失败");
    }

    // ── 运动控制命令 ────────────────────────────────────────

    [RelayCommand]
    private async Task SetModeAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        bool ok = await _motor.SetModeAsync(SelectedMode.Key);
        AppendLog(ok ? $"模式已设置: {SelectedMode.Value}" : $"模式设置失败: {SelectedMode.Value}");
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!int.TryParse(TargetVelocity, out int rpm)) { AppendLog("速度值无效"); return; }
        bool ok = await _motor.SetVelocityAsync(rpm);
        AppendLog(ok ? $"速度指令已发送: {rpm} rpm" : "速度指令失败");
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        AppendLog(await _motor.StopAsync() ? "停止指令已发送" : "停止指令失败");
    }

    // ── 位置往复模式命令 ─────────────────────────────────────

    [RelayCommand]
    private void StartPositionCycle()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!int.TryParse(PositionA, out int posA))      { AppendLog("位置 A 无效"); return; }
        if (!int.TryParse(PositionB, out int posB))      { AppendLog("位置 B 无效"); return; }
        if (!int.TryParse(PositionWindow, out int win))  { AppendLog("到位窗口无效"); return; }
        if (!int.TryParse(LoopCount, out int loops))     { AppendLog("循环次数无效"); return; }

        _cycleEngine?.Dispose();
        _cycleEngine = new PositionCycleEngine(
            (pos, ct) => _motor.SetPositionAsync(pos, ct),
            () => UserPosition);

        _cycleEngine.StatusChanged += msg => AppendLog(msg);
        _cycleEngine.Completed     += () => _dispatcher.Invoke(() => IsCycleRunning = false);
        _cycleEngine.Start(posA, posB, win, loops);
        IsCycleRunning = true;
        AppendLog($"往复运动启动 A={posA} B={posB} 窗口={win} 循环={( loops == 0 ? "∞" : loops)}");
    }

    [RelayCommand]
    private void StopPositionCycle()
    {
        _cycleEngine?.Stop();
        IsCycleRunning = false;
        AppendLog("往复运动已停止");
    }

    // ── 力矩模式命令 ─────────────────────────────────────────

    [RelayCommand]
    private async Task SetTorqueAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!short.TryParse(TargetTorque, out short torque)) { AppendLog("转矩值无效（范围 -32768~32767）"); return; }
        bool ok = await _motor.SetTorqueAsync(torque);
        AppendLog(ok ? $"转矩指令已发送: {torque} (×0.1%)" : "转矩指令失败");
    }

    [RelayCommand]
    private async Task SetTorqueParamsAsync()
    {
        if (_motor is null) { AppendLog("请先设置节点 ID"); return; }
        if (!int.TryParse(MaxSpeedRpm, out int maxRpm)) { AppendLog("最大速度无效"); return; }
        if (!int.TryParse(AccelMs,     out int accel))  { AppendLog("加减速时间无效"); return; }
        bool r1 = await _motor.SetTorqueMaxSpeedAsync(maxRpm);
        bool r2 = await _motor.SetTorqueRampAsync(accel);
        AppendLog(r1 && r2 ? $"力矩参数已设置: 最大速度={maxRpm}rpm 加减速={accel}ms"
                           : "力矩参数设置部分失败");
    }

    // ── 内部辅助 ────────────────────────────────────────────

    private void OnStateChanged(Cia402State state)
    {
        _dispatcher.Invoke(() =>
        {
            StateText  = state.ToString();
            StateColor = state switch
            {
                Cia402State.OperationEnabled    => "#2E7D32",
                Cia402State.SwitchedOn          => "#1565C0",
                Cia402State.ReadyToSwitchOn     => "#F57C00",
                Cia402State.QuickStopActive     => "#E65100",
                Cia402State.Fault               => "#C62828",
                Cia402State.FaultReactionActive => "#B71C1C",
                Cia402State.SwitchOnDisabled    => "#888888",
                _                               => "#888888"
            };
            AppendLog($"状态变化 → {state}");
        });
    }

    private void OnDataUpdated(MotorRealtimeData data)
    {
        _dispatcher.Invoke(() =>
        {
            StatusWordText    = $"0x{data.StatusWord:X4}";
            ActualVelocity    = data.ActualVelocity;
            AbsolutePosition  = data.AbsolutePosition;
            ActualTorque      = data.ActualTorque;
            ActualCurrentText = $"{data.ActualCurrent / 10.0:F1}";
            BusVoltage        = data.BusVoltage;
            AlarmCodeText     = AlarmDecoder.Decode(data.AlarmCode);
            CoilTemperature   = data.CoilTemperature;
            ModuleTemperature = data.ModuleTemperature;
            Encoder2Position  = data.Encoder2Position;
            ActualModeText    = $"0x{data.ActualMode:X2}";
            UserPosition      = data.UserPosition;
        });
    }

    private void ResetDisplay()
    {
        StateText = "Unknown"; StateColor = "#888888"; StatusWordText = "0x0000";
        ActualVelocity = 0; AbsolutePosition = 0; ActualTorque = 0;
        ActualCurrentText = "0.0"; BusVoltage = 0; AlarmCodeText = "无";
        CoilTemperature = 0; ModuleTemperature = 0; Encoder2Position = 0;
        ActualModeText = "-"; UserPosition = 0;
    }

    private void AppendLog(string msg)
    {
        _dispatcher.Invoke(() =>
        {
            var lines = Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            lines.Add($"{DateTime.Now:HH:mm:ss.fff}  {msg}");
            if (lines.Count > 300) lines.RemoveAt(0);
            Log = string.Join('\n', lines);
        });
    }

    public void Dispose()
    {
        _cycleEngine?.Dispose();
        if (_motor is not null)
        {
            _motor.StateChanged -= OnStateChanged;
            _motor.DataUpdated  -= OnDataUpdated;
            (_motor as IDisposable)?.Dispose();
        }
    }
}
