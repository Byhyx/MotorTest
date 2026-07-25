using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

public partial class StallTestViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly IUiDispatcher _dispatcher;
    private readonly INodeCommandBroker _broker;
    private readonly ISettingsService _settings;
    private readonly ISdoSnapshotStore _sdoSnapshotStore;

    private IMotorController? _motor;
    private byte _nodeId;
    private IDisposable? _testLease;
    private CancellationTokenSource? _cts;
    private bool _manualStopRequested;
    private bool _suppressSettingsSave;

    // ── 参数 ───────────────────────────────────────────
    [ObservableProperty] private int _stallTorque = 50;
    [ObservableProperty] private int _maxSpeed = 1000;
    [ObservableProperty] private int _torqueTimeoutMs = 5000;
    [ObservableProperty] private int _cycleCount = 1;
    [ObservableProperty] private int _alarmResetMaxCount = 3;
    [ObservableProperty] private int _cycleIntervalMs = 1000;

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
        ISettingsService settings,
        ISdoSnapshotStore sdoSnapshotStore)
    {
        _factory = factory;
        _dispatcher = dispatcher;
        _broker = broker;
        _settings = settings;
        _sdoSnapshotStore = sdoSnapshotStore;

        LoadSettings();
    }

    private void LoadSettings()
    {
        _suppressSettingsSave = true;
        var s = _settings.Current.StallTest;
        StallTorque = s.StallTorque;
        MaxSpeed = s.MaxSpeed;
        TorqueTimeoutMs = s.TorqueTimeoutMs;
        CycleCount = s.CycleCount;
        AlarmResetMaxCount = s.AlarmResetMaxCount;
        CycleIntervalMs = s.CycleIntervalMs;
        _suppressSettingsSave = false;
    }

    private void SaveSettings()
    {
        if (_suppressSettingsSave) return;
        var s = _settings.Current.StallTest;
        s.StallTorque = StallTorque;
        s.MaxSpeed = MaxSpeed;
        s.TorqueTimeoutMs = TorqueTimeoutMs;
        s.CycleCount = CycleCount;
        s.AlarmResetMaxCount = AlarmResetMaxCount;
        s.CycleIntervalMs = CycleIntervalMs;
        _ = _settings.SaveAsync();
    }

    partial void OnStallTorqueChanged(int value) => SaveSettings();
    partial void OnMaxSpeedChanged(int value) => SaveSettings();
    partial void OnTorqueTimeoutMsChanged(int value) => SaveSettings();
    partial void OnCycleCountChanged(int value) => SaveSettings();
    partial void OnAlarmResetMaxCountChanged(int value) => SaveSettings();
    partial void OnCycleIntervalMsChanged(int value) => SaveSettings();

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

                // 1. 切换扭矩模式
                AppendRunLog("切换扭矩模式...");
                if (!await _motor!.SetModeAsync(Cia402Mode.ProfileTorque, ct))
                {
                    AppendRunLog("切换扭矩模式失败，测试中止。");
                    throw new InvalidOperationException("切换扭矩模式失败");
                }

                // 2. 设置最高速度限制
                AppendRunLog($"设置最高速度限制：{MaxSpeed} rpm");
                await _motor.SetTorqueMaxSpeedAsync(MaxSpeed, ct);

                // 3. 上使能
                AppendRunLog("电机上使能...");
                if (!await _motor.EnableAsync(ct))
                {
                    AppendRunLog("电机上使能失败，测试中止。");
                    throw new InvalidOperationException("电机上使能失败");
                }

                await Task.Delay(100, ct);

                // 4. 下发目标扭矩值（设定单位 0.1%，需将 UI % 值 ×10 转换）
                var torque01Pct = StallTorque * 10;
                AppendRunLog($"下发目标扭矩值：{StallTorque}%（{torque01Pct} 单位）");
                await _motor.SetTorqueAsync(torque01Pct, ct);

                // 5. 等待报警码或扭矩超时（通过快照存储读取反馈数据）
                AppendRunLog("等待报警码或扭矩超时...");
                var alarmTriggered = await WaitForAlarmOrTorqueTimeoutAsync(ct);

                try
                {
                    if (!alarmTriggered)
                    {
                        // 先停止使能，再弹框提示
                        AppendRunLog("停止使能（扭矩超时）...");
                        try { await _motor.DisableAsync(CancellationToken.None); }
                        catch { }

                        var msg = $"堵转测试失败！\n\n第 {cycle} 次循环：扭矩已到达目标值 {StallTorque}%，" +
                                  $"但在 {TorqueTimeoutMs}ms 内未收到报警码。\n" +
                                  "请检查机构是否存在问题（如堵转机构未锁紧、电机空载等）。";
                        AppendRunLog(msg);
                        _dispatcher.Invoke(() =>
                            MessageBox.Show(msg, "扭矩异常", MessageBoxButton.OK, MessageBoxImage.Error));
                        throw new InvalidOperationException("扭矩超时未触发报警码");
                    }

                    // 6. 收到报警码 → 停止使能 → 复位报警 → 检测清除
                    AppendRunLog("停止使能...");
                    await _motor.DisableAsync(CancellationToken.None);

                    AppendRunLog($"开始复位报警（最多 {AlarmResetMaxCount} 次）...");
                    bool alarmCleared = false;
                    for (int retry = 1; retry <= AlarmResetMaxCount; retry++)
                    {
                        if (ct.IsCancellationRequested) break;
                        AppendRunLog($"  复位报警 {retry}/{AlarmResetMaxCount}...");
                        await _motor.FaultResetAsync(ct);
                        await Task.Delay(200, ct);
                        await _motor.EnableAsync(ct);
                        await Task.Delay(200, ct);

                        // 检测报警码是否清零
                        alarmCleared = await CheckAlarmClearedAsync(ct);
                        if (alarmCleared)
                        {
                            AppendRunLog($"  第 {retry} 次复位成功，报警码已清零。");
                            break;
                        }

                        if (retry < AlarmResetMaxCount)
                            await _motor.DisableAsync(CancellationToken.None);
                    }

                    if (!alarmCleared)
                    {
                        // 先停止使能，再弹框提示
                        AppendRunLog("停止使能（复位失败）...");
                        try { await _motor.DisableAsync(CancellationToken.None); }
                        catch { }

                        var msg = $"堵转测试失败！\n\n第 {cycle} 次循环：收到报警码后复位 {AlarmResetMaxCount} 次仍无法清零。" +
                                  "\n请检查电机状态。";
                        AppendRunLog(msg);
                        _dispatcher.Invoke(() =>
                            MessageBox.Show(msg, "复位报警失败", MessageBoxButton.OK, MessageBoxImage.Error));
                        throw new InvalidOperationException("复位报警失败");
                    }
                }
                finally
                {
                    // 安全兜底：确保停止使能
                    try { await _motor.DisableAsync(CancellationToken.None); }
                    catch { }
                }

                AppendRunLog($"===== 第 {cycle} 次循环完成 =====");

                // 循环间隔：当前循环完成后等待指定间隔时间，再进入下一循环
                if (cycle < CycleCount && CycleIntervalMs > 0)
                {
                    AppendRunLog($"等待循环间隔 {CycleIntervalMs}ms...");
                    try { await Task.Delay(CycleIntervalMs, ct); }
                    catch (OperationCanceledException) { break; }
                }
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
            if (_motor is not null)
            {
                AppendRunLog("停止使能（清理）...");
                try { await _motor.DisableAsync(CancellationToken.None); }
                catch { }
            }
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

    /// <summary>等待报警码或扭矩超时，满足任一即停止。返回 true=报警触发，false=扭矩超时。外部取消时抛出</summary>
    private async Task<bool> WaitForAlarmOrTorqueTimeoutAsync(CancellationToken ct)
    {
        bool torqueReached = false;
        DateTime? torqueReachTime = null;
        DateTime lastLogTime = DateTime.MinValue;
        var logIntervalMs = 1000;

        // 先等一小段时间让 TPDO 开始推送数据
        await Task.Delay(500, ct);

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // 从快照存储读取最新数据（共享数据源，与实时监控使用同一份数据）
            _sdoSnapshotStore.TryGetLatest(_nodeId, out var snapshot);
            var torque = snapshot.MotorData.ActualTorque;
            var current = snapshot.MotorData.ActualCurrent / 10.0; // ×0.1A → A
            var alarm = snapshot.MotorData.AlarmCode;

            // 定期打印扭矩/电流反馈值（每秒一次）
            var now = DateTime.UtcNow;
            if ((now - lastLogTime).TotalMilliseconds >= logIntervalMs)
            {
                AppendRunLog($"扭矩反馈：{torque}% | 电流：{current:F1}A | 目标：{StallTorque}% | 已达：{torqueReached} | 报警：0x{alarm:X8}");
                lastLogTime = now;
            }

            // 检查报警码
            if (alarm != 0)
            {
                var desc = AlarmDecoder.GetDescription(alarm);
                var alarmText = string.IsNullOrEmpty(desc)
                    ? $"0x{alarm:X8}"
                    : $"0x{alarm:X8}（{desc}）";
                AppendRunLog($"检测到报警码：{alarmText}，本轮结束。");
                return true;
            }

            // 检查扭矩是否到达目标
            if (!torqueReached && torque >= StallTorque)
            {
                torqueReached = true;
                torqueReachTime = DateTime.UtcNow;
                AppendRunLog($"扭矩已达到目标值 {StallTorque}%，开始扭矩超时计时（{TorqueTimeoutMs}ms）。");
            }

            // 扭矩到达后检查超时
            if (torqueReached && torqueReachTime.HasValue)
            {
                var elapsed = (DateTime.UtcNow - torqueReachTime.Value).TotalMilliseconds;
                if (elapsed >= TorqueTimeoutMs)
                {
                    AppendRunLog($"扭矩超时（{TorqueTimeoutMs}ms），当前扭矩：{torque}%，未收到报警码。");
                    return false;
                }
            }

            await Task.Delay(100, ct);
        }
    }

    /// <summary>检测报警码是否已清零，超时 3 秒</summary>
    private async Task<bool> CheckAlarmClearedAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            if (ct.IsCancellationRequested) return false;
            _sdoSnapshotStore.TryGetLatest(_nodeId, out var snapshot);
            if (snapshot.MotorData.AlarmCode == 0)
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
