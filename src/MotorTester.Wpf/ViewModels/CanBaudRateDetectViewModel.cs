using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Models;
using MotorTester.Wpf.Services;

namespace MotorTester.Wpf.ViewModels;

public partial class CanBaudRateDetectViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionViewModel _connection;
    private readonly CommunicationConnectService _connectService;
    private readonly CanBaudRateDetectionService _detectionService;

    private CancellationTokenSource? _detectCts;
    private bool _wasConnectedBeforeDetect;
    private uint _originalDeviceIndex;
    private uint _originalChannel;
    private BaudRate _originalBaudRate;

    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private int _listenWindowMs = 3000;
    [ObservableProperty] private bool _enableActiveProbe;
    [ObservableProperty] private bool _isDetecting;
    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private BaudRate? _recommendedBaudRate;
    [ObservableProperty] private CanBaudRateDetectionResult? _selectedResult;

    public ObservableCollection<CanBaudRateDetectionResult> Results { get; } = [];

    public string RecommendedBaudText => RecommendedBaudRate?.ToString() ?? "-";

    public CanBaudRateDetectViewModel(
        ConnectionViewModel connection,
        CommunicationConnectService connectService,
        CanBaudRateDetectionService detectionService)
    {
        _connection = connection;
        _connectService = connectService;
        _detectionService = detectionService;

        DeviceIndex = _connection.DeviceIndex;
        Channel = _connection.Channel;
    }

    partial void OnIsDetectingChanged(bool value)
    {
        StartDetectCommand.NotifyCanExecuteChanged();
        CancelDetectCommand.NotifyCanExecuteChanged();
        ApplyDetectedBaudCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedResultChanged(CanBaudRateDetectionResult? value)
    {
        ApplyDetectedBaudCommand.NotifyCanExecuteChanged();
    }

    partial void OnRecommendedBaudRateChanged(BaudRate? value)
    {
        OnPropertyChanged(nameof(RecommendedBaudText));
        ApplyDetectedBaudCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStartDetect))]
    private async Task StartDetectAsync()
    {
        if (ListenWindowMs is < 200 or > 10000)
        {
            StatusText = "监听时长范围为 200~10000ms。";
            return;
        }

        _detectCts?.Cancel();
        _detectCts?.Dispose();
        _detectCts = new CancellationTokenSource();

        Results.Clear();
        SelectedResult = null;
        RecommendedBaudRate = null;
        IsDetecting = true;

        _wasConnectedBeforeDetect = _connection.IsConnected;
        _originalDeviceIndex = _connection.DeviceIndex;
        _originalChannel = _connection.Channel;
        _originalBaudRate = _connection.SelectedBaudRate;

        try
        {
            StatusText = _wasConnectedBeforeDetect
                ? "侦测中（将临时断开并在结束后恢复原连接）..."
                : "侦测中...";

            var allResults = new List<CanBaudRateDetectionResult>(4);

            await foreach (var item in _detectionService.DetectAsync(
                DeviceIndex,
                Channel,
                ListenWindowMs,
                EnableActiveProbe,
                _detectCts.Token))
            {
                allResults.Add(item);
                Results.Add(item);
                StatusText = $"侦测中... ({allResults.Count}/4) {item.BaudRate}: {item.Message}";
            }

            var best = allResults
                .Where(x => x.IsSuccessful)
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.HeartbeatFrames)
                .ThenByDescending(x => x.ProbeResponseFrames)
                .FirstOrDefault();

            if (best is not null && best.Score > 0)
            {
                RecommendedBaudRate = best.BaudRate;
                SelectedResult = best;
                StatusText = $"侦测完成，推荐波特率: {best.BaudRate}";
            }
            else
            {
                SelectedResult = allResults.FirstOrDefault(x => x.IsSuccessful) ?? allResults.FirstOrDefault();
                StatusText = "侦测完成，未检测到有效流量，可尝试开启主动探测后重试。";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "侦测已取消。";
        }
        catch (Exception ex)
        {
            StatusText = $"侦测失败: {ex.Message}";
        }
        finally
        {
            if (_wasConnectedBeforeDetect)
                await RestoreOriginalConnectionAsync();

            IsDetecting = false;
            _detectCts?.Dispose();
            _detectCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelDetect))]
    private void CancelDetect()
    {
        _detectCts?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanApplyDetectedBaud))]
    private async Task ApplyDetectedBaudAsync()
    {
        var baudRate = SelectedResult?.BaudRate ?? RecommendedBaudRate;
        if (!baudRate.HasValue)
        {
            StatusText = "请先执行侦测并选择一个可用结果。";
            return;
        }

        try
        {
            StatusText = $"正在应用 {baudRate.Value}...";
            _connection.DeviceIndex = DeviceIndex;
            _connection.Channel = Channel;
            _connection.SelectedBaudRate = baudRate.Value;

            await _connectService.ConnectCanAndSaveAsync(DeviceIndex, Channel, baudRate.Value);
            StatusText = $"已应用并保存: {baudRate.Value}";
        }
        catch (Exception ex)
        {
            StatusText = $"应用失败: {ex.Message}";
        }
    }

    private bool CanStartDetect() => !IsDetecting;
    private bool CanCancelDetect() => IsDetecting;
    private bool CanApplyDetectedBaud() => !IsDetecting && (SelectedResult is not null || RecommendedBaudRate.HasValue);

    private async Task RestoreOriginalConnectionAsync()
    {
        try
        {
            await _connectService.ConnectCanAsync(_originalDeviceIndex, _originalChannel, _originalBaudRate);
            _connection.DeviceIndex = _originalDeviceIndex;
            _connection.Channel = _originalChannel;
            _connection.SelectedBaudRate = _originalBaudRate;
            StatusText = $"{StatusText} 已恢复原连接。";
        }
        catch (Exception ex)
        {
            StatusText = $"{StatusText} 原连接恢复失败: {ex.Message}";
        }
    }

    public void Dispose()
    {
        _detectCts?.Cancel();
        _detectCts?.Dispose();
        _detectCts = null;
    }
}
