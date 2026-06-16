using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Peripherals;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

public partial class StallTestViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly IUiDispatcher _dispatcher;
    private readonly INodeCommandBroker _broker;
    private readonly IModbusClient _modbus;
    private readonly ModbusViewModel _modbusVm;
    private readonly ISettingsService _settings;
    private readonly RelayModuleExecutor _relayExecutor = new();

    private IMotorController? _motor;
    private byte _nodeId;
    private IDisposable? _testLease;
    private CancellationTokenSource? _cts;
    private bool _manualStopRequested;
    private uint _latestAlarmCode;
    private bool _suppressSettingsSave;

    // ── 参数 ───────────────────────────────────────────
    [ObservableProperty] private int _runSpeed = 100;
    [ObservableProperty] private int _startDelayMs = 1000;
    [ObservableProperty] private int _cycleCount = 1;
    [ObservableProperty] private int _alarmResetMaxCount = 3;
    [ObservableProperty] private int _alarmDetectTimeoutMs = 10000;

    // ── 状态 ───────────────────────────────────────────
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _stateText = "就绪";
    [ObservableProperty] private int _currentCycle;

    // ── 运行日志 ───────────────────────────────────────
    private const int MaxRunLogLines = 600;
    private readonly Queue<string> _runLogLines = new();
    [ObservableProperty] private string _runLog = "";
    [ObservableProperty] private bool _autoScrollLog = true;

    public StallTestViewModel(
        IMotorControllerFactory factory,
        IUiDispatcher dispatcher,
        INodeCommandBroker broker,
        IModbusClient modbus,
        ModbusViewModel modbusVm,
        ISettingsService settings)
    {
        _factory = factory;
        _dispatcher = dispatcher;
        _broker = broker;
        _modbus = modbus;
        _modbusVm = modbusVm;
        _settings = settings;

        LoadSettings();
    }

    private void LoadSettings()
    {
        _suppressSettingsSave = true;
        var s = _settings.Current.StallTest;
        RunSpeed = s.RunSpeed;
        StartDelayMs = s.StartDelayMs;
        CycleCount = s.CycleCount;
        AlarmResetMaxCount = s.AlarmResetMaxCount;
        AlarmDetectTimeoutMs = s.AlarmDetectTimeoutMs;
        _suppressSettingsSave = false;
    }

    private void SaveSettings()
    {
        if (_suppressSettingsSave) return;
        var s = _settings.Current.StallTest;
        s.RunSpeed = RunSpeed;
        s.StartDelayMs = StartDelayMs;
        s.CycleCount = CycleCount;
        s.AlarmResetMaxCount = AlarmResetMaxCount;
        s.AlarmDetectTimeoutMs = AlarmDetectTimeoutMs;
        _ = _settings.SaveAsync();
    }

    partial void OnRunSpeedChanged(int value) => SaveSettings();
    partial void OnStartDelayMsChanged(int value) => SaveSettings();
    partial void OnCycleCountChanged(int value) => SaveSettings();
    partial void OnAlarmResetMaxCountChanged(int value) => SaveSettings();
    partial void OnAlarmDetectTimeoutMsChanged(int value) => SaveSettings();

    public void SetNodeId(byte nodeId)
    {
        _nodeId = nodeId;
        ReleaseWriteLease();
        DisposeEngine();
        _motor = _factory.Create(nodeId);
    }

    // ── 测试控制 ───────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void StartTest()
    {
        if (_motor is null) return;
        if (CycleCount < 1)
        {
            MessageBox.Show("循环次数必须大于 0。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryAcquireWrite("StallTest.Run", out var writeLease))
            return;

        ReleaseWriteLease();
        _testLease = writeLease;

        try
        {
            ClearRunLog();
            AutoScrollLog = true;
            AppendRunLog("准备启动堵转测试...");

            _manualStopRequested = false;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            StateText = "运行中";
            StartTestCommand.NotifyCanExecuteChanged();
            StopTestCommand.NotifyCanExecuteChanged();

            _ = RunStallTestAsync(_cts.Token);
        }
        catch
        {
            AppendRunLog("启动失败。");
            ReleaseWriteLease();
            throw;
        }
    }

    private bool CanStart() => !IsRunning && _motor is not null;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopTest()
    {
        _manualStopRequested = true;
        AppendRunLog("收到停止请求。");
        _cts?.Cancel();
    }

    private bool CanStop() => IsRunning;

    [RelayCommand]
    private void ClearRunLog()
    {
        _runLogLines.Clear();
        RunLog = "";
    }

    // ── 核心测试逻辑 ──────────────────────────────────

    private async Task RunStallTestAsync(CancellationToken ct)
    {
        var relayConfig = _modbusVm.BuildRelayModuleConfig();
        Exception? lastError = null;

        try
        {
            for (int cycle = 1; cycle <= CycleCount; cycle++)
            {
                if (ct.IsCancellationRequested || _manualStopRequested)
                    break;

                _dispatcher.Invoke(() =>
                {
                    CurrentCycle = cycle;
                    StateText = $"第 {cycle}/{CycleCount} 次循环";
                });
                AppendRunLog($"===== 第 {cycle}/{CycleCount} 次循环开始 =====");

                // 1. 切换速度模式 + 上使能 + 设置速度
                AppendRunLog("切换速度模式...");
                if (!await _motor!.SetModeAsync(Cia402Mode.ProfileVelocity, ct))
                {
                    AppendRunLog("切换速度模式失败，测试中止。");
                    throw new InvalidOperationException("切换速度模式失败");
                }

                AppendRunLog("电机上使能...");
                if (!await _motor.EnableAsync(ct))
                {
                    AppendRunLog("电机上使能失败，测试中止。");
                    throw new InvalidOperationException("电机上使能失败");
                }

                // 使能后延时 100ms 再下发速度，确保驱动就绪
                await Task.Delay(100, ct);

                AppendRunLog($"下发运行速度：{RunSpeed} rpm");
                await _motor.SetVelocityAsync(RunSpeed, ct);

                // 2. 等待启动延时
                AppendRunLog($"等待启动延时 {StartDelayMs} ms...");
                await Task.Delay(StartDelayMs, ct);

                // 订阅报警码
                _latestAlarmCode = 0;
                _motor.DataUpdated += OnMotorDataUpdated;

                try
                {
                    // 3. 触发继电器打开
                    AppendRunLog("触发继电器打开（模拟堵转）...");
                    await _relayExecutor.WriteOnAsync(_modbus, relayConfig, ModbusPriority.High, ct);

                    // 4. 等待检测报警码
                    AppendRunLog("等待检测报警码...");
                    await DetectAlarmCodeAsync(ct);

                    // 5. 触发继电器关闭
                    AppendRunLog("触发继电器关闭...");
                    await _relayExecutor.WriteOffAsync(_modbus, relayConfig, ModbusPriority.High, ct);

                    // 6. 重新上使能 + 检测报警码是否清零
                    AppendRunLog("重新上使能...");
                    await _motor.FaultResetAsync(ct);
                    await _motor.EnableAsync(ct);

                    if (await WaitForAlarmCodeClearAsync(ct))
                    {
                        AppendRunLog($"报警码已清零，第 {cycle} 次循环通过。");
                    }
                    else
                    {
                        // 7. 报警码未清零，循环复位重试
                        AppendRunLog($"报警码未清零，开始复位重试（最多 {AlarmResetMaxCount} 次）...");
                        bool recovered = false;
                        for (int retry = 1; retry <= AlarmResetMaxCount; retry++)
                        {
                            if (ct.IsCancellationRequested) break;
                            AppendRunLog($"  复位重试 {retry}/{AlarmResetMaxCount}...");
                            await _motor.FaultResetAsync(ct);
                            await Task.Delay(500, ct);
                            await _motor.EnableAsync(ct);

                            if (await WaitForAlarmCodeClearAsync(ct))
                            {
                                AppendRunLog($"  第 {retry} 次复位成功，报警码已清零。");
                                recovered = true;
                                break;
                            }
                        }

                        if (!recovered)
                        {
                            var msg = $"堵转测试失败！\n\n第 {cycle} 次循环后报警码异常，" +
                                      $"已复位 {AlarmResetMaxCount} 次仍无法清零。\n" +
                                      $"当前报警码：0x{_latestAlarmCode:X8}";
                            AppendRunLog(msg);
                            _dispatcher.Invoke(() =>
                                MessageBox.Show(msg, "堵转测试失败", MessageBoxButton.OK, MessageBoxImage.Error));
                            throw new InvalidOperationException("报警码无法清零");
                        }
                    }
                }
                finally
                {
                    _motor.DataUpdated -= OnMotorDataUpdated;
                }

                AppendRunLog($"===== 第 {cycle} 次循环完成 =====");
            }

            if (!_manualStopRequested && !ct.IsCancellationRequested)
            {
                AppendRunLog("堵转测试全部循环完成，测试通过！");
                _dispatcher.Invoke(() =>
                    MessageBox.Show("堵转测试全部循环完成，测试通过！", "堵转测试成功",
                        MessageBoxButton.OK, MessageBoxImage.Information));
            }
        }
        catch (OperationCanceledException)
        {
            AppendRunLog(_manualStopRequested ? "测试已手动停止。" : "测试已取消。");
        }
        catch (Exception ex)
        {
            lastError = ex;
            AppendRunLog($"测试异常：{ex.Message}");
        }
        finally
        {
            _motor!.DataUpdated -= OnMotorDataUpdated;
            _dispatcher.Invoke(() =>
            {
                IsRunning = false;
                StateText = _manualStopRequested ? "已停止" : (lastError is not null ? "异常终止" : "完成");
                CurrentCycle = 0;
                StartTestCommand.NotifyCanExecuteChanged();
                StopTestCommand.NotifyCanExecuteChanged();
            });
            ReleaseWriteLease();
        }
    }

    private void OnMotorDataUpdated(MotorRealtimeData data)
    {
        _latestAlarmCode = data.AlarmCode;
    }

    private async Task DetectAlarmCodeAsync(CancellationToken ct)
    {
        var timeout = TimeSpan.FromMilliseconds(AlarmDetectTimeoutMs);
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (ct.IsCancellationRequested) return;
            if (_latestAlarmCode != 0)
            {
                AppendRunLog($"检测到报警码：0x{_latestAlarmCode:X8}");
                return;
            }
            await Task.Delay(100, ct);
        }

        AppendRunLog($"报警码检测超时（{timeout.TotalSeconds}秒），未检测到报警码。");
    }

    private async Task<bool> WaitForAlarmCodeClearAsync(CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(5);
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (ct.IsCancellationRequested) return false;
            if (_latestAlarmCode == 0)
                return true;
            await Task.Delay(100, ct);
        }

        return false;
    }

    // ── 日志 ───────────────────────────────────────────

    public void AppendRunLog(string message)
    {
        _dispatcher.Invoke(() =>
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
            _runLogLines.Enqueue(line);
            while (_runLogLines.Count > MaxRunLogLines)
                _runLogLines.Dequeue();
            RunLog = string.Join(Environment.NewLine, _runLogLines);
        });
    }

    // ── 写租约 ─────────────────────────────────────────

    private bool TryAcquireWrite(string owner, out IDisposable lease)
    {
        lease = null!;
        if (_broker.TryAcquire(_nodeId, NodeTaskKind.Write, owner, out var rawLease) && rawLease is not null)
        {
            lease = rawLease;
            return true;
        }
        var busyOwner = _broker.GetOwner(_nodeId, NodeTaskKind.Write);
        AppendRunLog($"无法获取写权限：节点 0x{_nodeId:X2} 正被 [{busyOwner}] 占用。");
        return false;
    }

    private void ReleaseWriteLease()
    {
        _testLease?.Dispose();
        _testLease = null;
    }

    // ── 清理 ───────────────────────────────────────────

    private void DisposeEngine()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        if (_motor is not null)
            _motor.DataUpdated -= OnMotorDataUpdated;
        _motor = null;
    }

    public async Task StopAsync()
    {
        _manualStopRequested = true;
        _cts?.Cancel();
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        ReleaseWriteLease();
        DisposeEngine();
    }
}
