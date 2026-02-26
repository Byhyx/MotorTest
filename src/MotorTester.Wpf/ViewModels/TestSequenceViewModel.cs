using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Settings;
using MotorTester.Core.TestSequence;

namespace MotorTester.Wpf.ViewModels;

public partial class TestSequenceViewModel : ObservableObject, IDisposable
{
    private readonly IMotorControllerFactory _factory;
    private readonly ISettingsService        _settings;
    private readonly IUiDispatcher           _dispatcher;

    private IMotorController?    _motor;
    private TestSequenceEngine?  _engine;

    // ── 节点配置 ────────────────────────────────────────────
    [ObservableProperty] private string _nodeIdInput = "1";
    [ObservableProperty] private string _activeNodeId = "未选择";

    // ── 测试参数 ─────────────────────────────────────────────
    [ObservableProperty] private int _targetSpeedRpm;
    [ObservableProperty] private int _runTimeS;
    [ObservableProperty] private int _stopTimeS;
    [ObservableProperty] private int _loopCount;

    // ── 状态显示 ─────────────────────────────────────────────
    [ObservableProperty] private string _stateText    = "空闲";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private int    _completedLoops;
    [ObservableProperty] private double _phaseProgress;   // 0~1，用于 ProgressBar
    [ObservableProperty] private bool   _isRunning;

    public TestSequenceViewModel(
        IMotorControllerFactory factory,
        ISettingsService settings,
        IUiDispatcher dispatcher)
    {
        _factory    = factory;
        _settings   = settings;
        _dispatcher = dispatcher;

        var s = settings.Current.TestSequence;
        _targetSpeedRpm = s.TargetSpeedRpm;
        _runTimeS       = s.RunTimeS;
        _stopTimeS      = s.StopTimeS;
        _loopCount      = s.LoopCount;
    }

    // ── 节点切换 ────────────────────────────────────────────

    [RelayCommand]
    private void ApplyNodeId()
    {
        var input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out var id1) && SetNode(id1)
            : byte.TryParse(input, out var id2) && SetNode(id2);
        if (!ok) ActiveNodeId = "节点 ID 无效";
    }

    private bool SetNode(byte nodeId)
    {
        if (nodeId == 0) return false;
        DisposeEngine();
        _motor = _factory.Create(nodeId);
        ActiveNodeId = $"节点 0x{nodeId:X2}";
        return true;
    }

    // ── 测试控制 ─────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void StartTest()
    {
        if (_motor is null) return;

        SaveSettings();

        var config = new TestConfig
        {
            TargetSpeedRpm  = TargetSpeedRpm,
            RunTimeS        = RunTimeS,
            StopTimeS       = StopTimeS,
            LoopCount       = LoopCount,
            RecordFilePath  = BuildRecordPath(),
        };

        _engine = new TestSequenceEngine(_motor);
        _engine.StateChanged += OnEngineStateChanged;
        _engine.Start(config);

        IsRunning = true;
        StartTestCommand.NotifyCanExecuteChanged();
        StopTestCommand.NotifyCanExecuteChanged();
    }

    private bool CanStart() => !IsRunning && _motor is not null;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void StopTest()
    {
        _engine?.Stop();
    }

    private bool CanStop() => IsRunning;

    // ── 引擎事件回调 ─────────────────────────────────────────

    private void OnEngineStateChanged()
    {
        if (_engine is null) return;
        var e = _engine;

        _dispatcher.Invoke(() =>
        {
            CompletedLoops = e.CompletedLoops;

            switch (e.State)
            {
                case TestSequenceState.Running:
                    StateText    = "运行中";
                    PhaseProgress = e.PhaseTotalS > 0 ? e.PhaseElapsedS / e.PhaseTotalS : 0;
                    ProgressText  = $"第 {e.CompletedLoops + 1} 次循环  {e.PhaseElapsedS:F1}s / {e.PhaseTotalS:F0}s";
                    break;
                case TestSequenceState.Stopping:
                    StateText    = "停止中";
                    PhaseProgress = 1;
                    ProgressText  = "";
                    break;
                case TestSequenceState.Waiting:
                    StateText    = "等待中";
                    PhaseProgress = e.PhaseTotalS > 0 ? e.PhaseElapsedS / e.PhaseTotalS : 0;
                    ProgressText  = $"等待 {e.PhaseElapsedS:F1}s / {e.PhaseTotalS:F0}s";
                    break;
                case TestSequenceState.Idle:
                    StateText    = "空闲";
                    PhaseProgress = 0;
                    ProgressText  = "";
                    IsRunning    = false;
                    StartTestCommand.NotifyCanExecuteChanged();
                    StopTestCommand.NotifyCanExecuteChanged();
                    break;
            }
        });
    }

    // ── 辅助 ─────────────────────────────────────────────────

    private static string BuildRecordPath()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "records");
        return Path.Combine(dir, $"test_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
    }

    private void SaveSettings()
    {
        var s = _settings.Current.TestSequence;
        s.TargetSpeedRpm = TargetSpeedRpm;
        s.RunTimeS       = RunTimeS;
        s.StopTimeS      = StopTimeS;
        s.LoopCount      = LoopCount;
        _ = _settings.SaveAsync();
    }

    private void DisposeEngine()
    {
        if (_engine is null) return;
        _engine.StateChanged -= OnEngineStateChanged;
        _engine.Dispose();
        _engine = null;
    }

    public void Dispose() => DisposeEngine();
}
