using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Models;
using MotorTester.Core.Settings;

namespace MotorTester.Wpf.ViewModels;

public partial class ConnectionViewModel : ObservableObject
{
    private readonly ICanBus _canBus;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcher _dispatcher;

    [ObservableProperty] private uint _deviceIndex;
    [ObservableProperty] private uint _channel;
    [ObservableProperty] private BaudRate _selectedBaudRate = BaudRate.Baud500K;
    [ObservableProperty] private string _statusText = "未连接";
    [ObservableProperty] private bool _isConnected;

    public BaudRate[] BaudRates { get; } = Enum.GetValues<BaudRate>();

    public ConnectionViewModel(ICanBus canBus, ISettingsService settings, IUiDispatcher dispatcher)
    {
        _canBus     = canBus;
        _settings   = settings;
        _dispatcher = dispatcher;

        var conn = settings.Current.Connection;
        DeviceIndex       = conn.DeviceIndex;
        Channel           = conn.Channel;
        SelectedBaudRate  = Enum.TryParse<BaudRate>(conn.BaudRate, out var br) ? br : BaudRate.Baud500K;

        _canBus.StatusChanged += OnStatusChanged;
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        try
        {
            StatusText = "连接中...";
            var config = new CanBusConfig
            {
                DeviceIndex = DeviceIndex,
                Channel     = Channel,
                BaudRate    = SelectedBaudRate
            };
            await _canBus.OpenAsync(config);

            _settings.Current.Connection.DeviceIndex = DeviceIndex;
            _settings.Current.Connection.Channel     = Channel;
            _settings.Current.Connection.BaudRate    = SelectedBaudRate.ToString();
            await _settings.SaveAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"连接失败: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private void Disconnect()
    {
        _canBus.Close();
    }

    private bool CanConnect()    => !IsConnected;
    private bool CanDisconnect() => IsConnected;

    private void OnStatusChanged(CanBusStatus status)
    {
        _dispatcher.Invoke(() =>
        {
            IsConnected = status == CanBusStatus.Connected;
            StatusText  = status switch
            {
                CanBusStatus.Connected    => $"已连接  DEV{DeviceIndex} CH{Channel} {SelectedBaudRate}",
                CanBusStatus.Disconnected => "未连接",
                CanBusStatus.Error        => "发送错误",
                _                         => "未知状态"
            };
            ConnectCommand.NotifyCanExecuteChanged();
            DisconnectCommand.NotifyCanExecuteChanged();
        });
    }
}
