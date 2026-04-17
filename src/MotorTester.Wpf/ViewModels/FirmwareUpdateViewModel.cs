using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Core.Protocols;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace MotorTester.Wpf.ViewModels;

public partial class NodeItem : ObservableObject
{
    public byte NodeId { get; init; }
    [ObservableProperty] private string _version = "未读取";
    [ObservableProperty] private int _progress;
}

public partial class FirmwareUpdateViewModel : ObservableObject, IDisposable
{
    private readonly FirmwareUpdateService _updateService;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICanBus _canBus;
    private readonly INmtService _nmtService;

    public ObservableCollection<NodeItem> Nodes { get; } = new();
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadVersionCommand))]
    private NodeItem? _selectedNode;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private string _filePath = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private bool _isUpdating;

    public FirmwareUpdateViewModel(FirmwareUpdateService updateService, IUiDispatcher dispatcher, ICanBus canBus, INmtService nmtService)
    {
        _updateService = updateService;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;
        _canBus.FrameReceived += OnFrameReceived;
        _nmtService.NodeStateChanged += OnNodeStateChanged;
    }

    private void OnNodeStateChanged(byte nodeId, NmtState state)
    {
        _dispatcher.Invoke(() =>
        {
            if (!Nodes.Any(n => n.NodeId == nodeId))
            {
                Nodes.Add(new NodeItem { NodeId = nodeId });
            }
        });
    }

    private void OnFrameReceived(CanFrame frame)
    {
        var node = Nodes.FirstOrDefault(n => 0x580 + n.NodeId == frame.Id);
        if (node != null && frame.DataLength >= 4 && frame.GetByte(0) == 0xCC && frame.GetByte(1) == 0xDD)
        {
            var version = $"{frame.GetByte(2):X2}{frame.GetByte(3):X2}";
            _dispatcher.Invoke(() => node.Version = version);
        }
    }

    [RelayCommand]
    private void SelectFile()
    {
        var dlg = new OpenFileDialog { Filter = "固件文件 (*.bin)|*.bin|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog() == true) FilePath = dlg.FileName;
    }

    [RelayCommand(CanExecute = nameof(CanReadVersion))]
    private async Task ReadVersionAsync()
    {
        if (SelectedNode == null) return;
        try
        {
            var frame = new CanFrame(0x600u + SelectedNode.NodeId, new byte[] { 0x20, 0x20 });
            _canBus.Send(frame);
            await Task.Delay(100);
        }
        catch (Exception ex)
        {
            SelectedNode.Version = $"读取失败: {ex.Message}";
        }
    }

    private bool CanReadVersion() => SelectedNode != null;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        if (SelectedNode == null || string.IsNullOrEmpty(FilePath)) return;

        IsUpdating = true;
        SelectedNode.Progress = 0;

        try
        {
            var data = await File.ReadAllBytesAsync(FilePath);
            var currentNode = SelectedNode;
            var progress = new Progress<int>(p => _dispatcher.Invoke(() => currentNode.Progress = p));
            var success = await _updateService.UpdateFirmwareAsync(currentNode.NodeId, data, progress, default);

            _dispatcher.Invoke(() => MessageBox.Show(success ? "升级成功" : "升级失败", "提示", MessageBoxButton.OK,
                success ? MessageBoxImage.Information : MessageBoxImage.Error));
        }
        catch (Exception ex)
        {
            _dispatcher.Invoke(() => MessageBox.Show($"升级异常: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error));
        }
        finally
        {
            IsUpdating = false;
        }
    }

    private bool CanUpdate() => !IsUpdating && SelectedNode != null && !string.IsNullOrEmpty(FilePath);

    public void Dispose()
    {
        _canBus.FrameReceived -= OnFrameReceived;
        _nmtService.NodeStateChanged -= OnNodeStateChanged;
    }
}
