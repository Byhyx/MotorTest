using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Firmware;
using MotorTester.Core.Models;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Core.Settings;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;

namespace MotorTester.Wpf.ViewModels;

public sealed record BaudOption(BaudRate Value, string Display);

public partial class NodeItem : ObservableObject
{
    public byte NodeId { get; init; }
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _version = "未读取";
    [ObservableProperty] private int _progress;
    [ObservableProperty] private string _status = "就绪";
    [ObservableProperty] private string? _paramFilePath;
    [ObservableProperty] private bool _paramFileIsManual;

    public string ParamFileName => string.IsNullOrWhiteSpace(ParamFilePath)
        ? "未匹配"
        : Path.GetFileName(ParamFilePath);

    partial void OnParamFilePathChanged(string? value) => OnPropertyChanged(nameof(ParamFileName));
}

public partial class FirmwareUpdateViewModel : ObservableObject, IDisposable
{
    private readonly FirmwareUpdateService _updateService;
    private readonly MotorParamImportService _paramService;
    private readonly MotorParamFileResolver _paramFileResolver;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICanBus _canBus;
    private readonly INmtService _nmtService;
    private readonly ISettingsService _settings;
    private CancellationTokenSource? _operationCts;
    private bool _disposed;
    private bool _syncingSelectAll;
    private MotorDirection _selectedDirection = MotorDirection.Forward;

    public const string UpgradeTypeStandard = "标准";
    public const string UpgradeTypeF503 = "F503";

    public IReadOnlyList<string> UpgradeTypes { get; } = [UpgradeTypeStandard, UpgradeTypeF503];
    public IReadOnlyList<byte> ManualNodeIds { get; } = Enumerable.Range(1, 127).Select(i => (byte)i).ToList();
    public IReadOnlyList<BaudOption> BaudOptions { get; } =
    [
        new(BaudRate.Baud125K, "125K"),
        new(BaudRate.Baud250K, "250K"),
        new(BaudRate.Baud500K, "500K"),
        new(BaudRate.Baud1000K, "1000K")
    ];
    public ObservableCollection<string> ReductionRatios { get; } = new();

    public ObservableCollection<NodeItem> Nodes { get; } = new();
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadVersionCommand))]
    private NodeItem? _selectedNode;
    [ObservableProperty]
    private string _selectedUpgradeType = UpgradeTypeStandard;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private string _filePath = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadVersionCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopUpgradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendDirectionClearCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportParametersCommand))]
    private bool _isUpdating;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadVersionCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopUpgradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendDirectionClearCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportParametersCommand))]
    private bool _isParamBusy;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwitchBaudRateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScanNodesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RecoverBootloaderCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReadVersionCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopUpgradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SendDirectionClearCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportParametersCommand))]
    private bool _isConnectingBusy;
    [ObservableProperty]
    private bool _isAllSelected = true;
    [ObservableProperty]
    private string _selectionSummary = "已勾选 0 个节点";
    [ObservableProperty]
    private byte _manualNodeId = 1;
    [ObservableProperty]
    private string? _selectedReductionRatio;
    [ObservableProperty]
    private BaudOption? _selectedBaudOption;
    [ObservableProperty]
    private string _connectionStatus = string.Empty;
    [ObservableProperty]
    private string _versionStatusText = "固件版本: 未读取";

    // Bootloader 通信参数：部分驱动器 Bootloader 使用固定站号/波特率，
    // 与应用层参数无关。默认按现场验证结果使用 2 号站 + 500K。
    public IReadOnlyList<string> BootloaderBaudOptions { get; } = ["跟随当前", "125K", "250K", "500K", "1000K"];
    [ObservableProperty]
    private bool _useApplicationNodeForBootloader;
    [ObservableProperty]
    private byte _bootloaderNodeId = 2;
    [ObservableProperty]
    private string _selectedBootloaderBaud = "500K";

    // 多个轴共用同一 Bootloader 站号时，可广播同时擦写，总耗时接近单轴
    [ObservableProperty]
    private bool _useBroadcastUpgrade = true;

    public bool IsOperationBusy => IsUpdating || IsParamBusy || IsConnectingBusy;
    public bool IsF503Selected => SelectedUpgradeType == UpgradeTypeF503;

    public MotorDirection SelectedDirection
    {
        get => _selectedDirection;
        set
        {
            if (!SetProperty(ref _selectedDirection, value)) return;
            OnPropertyChanged(nameof(IsForwardDirection));
            OnPropertyChanged(nameof(IsReverseDirection));
        }
    }

    public bool IsForwardDirection
    {
        get => SelectedDirection == MotorDirection.Forward;
        set { if (value) SelectedDirection = MotorDirection.Forward; }
    }

    public bool IsReverseDirection
    {
        get => SelectedDirection == MotorDirection.Reverse;
        set { if (value) SelectedDirection = MotorDirection.Reverse; }
    }

    public FirmwareUpdateViewModel(
        FirmwareUpdateService updateService,
        MotorParamImportService paramService,
        IUiDispatcher dispatcher,
        ICanBus canBus,
        INmtService nmtService,
        ISettingsService settings,
        string? paramRootDirectory = null)
    {
        _updateService = updateService;
        _paramService = paramService;
        _dispatcher = dispatcher;
        _canBus = canBus;
        _nmtService = nmtService;
        _settings = settings;
        _paramFileResolver = new MotorParamFileResolver(
            paramRootDirectory ?? Path.Combine(AppContext.BaseDirectory, "MotorParams"));

        var currentBaud = Enum.TryParse<BaudRate>(_settings.Current.Connection.BaudRate, out var parsedBaud)
            ? parsedBaud
            : BaudRate.Baud500K;
        _selectedBaudOption = BaudOptions.First(o => o.Value == currentBaud);
        _connectionStatus = $"当前 CAN 波特率：{_selectedBaudOption.Display}";

        foreach (var ratio in _paramFileResolver.GetReductionRatios())
            ReductionRatios.Add(ratio);
        _selectedReductionRatio = ReductionRatios.FirstOrDefault();

        _canBus.FrameReceived += OnFrameReceived;
        _nmtService.NodeStateChanged += OnNodeStateChanged;
    }

    partial void OnSelectedUpgradeTypeChanged(string value)
    {
        OnPropertyChanged(nameof(IsF503Selected));
        SendDirectionClearCommand.NotifyCanExecuteChanged();
        ImportParametersCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsUpdatingChanged(bool value) => OnPropertyChanged(nameof(IsOperationBusy));
    partial void OnIsParamBusyChanged(bool value) => OnPropertyChanged(nameof(IsOperationBusy));
    partial void OnIsConnectingBusyChanged(bool value) => OnPropertyChanged(nameof(IsOperationBusy));

    // ── 连接参数（站号扫描 / 波特率切换）──────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRunConnectionOperation))]
    private async Task SwitchBaudRateAsync()
    {
        if (SelectedBaudOption is null) return;

        IsConnectingBusy = true;
        try
        {
            var connection = _settings.Current.Connection;
            await _canBus.OpenAsync(new CanBusConfig
            {
                DeviceIndex = connection.DeviceIndex,
                Channel = connection.Channel,
                BaudRate = SelectedBaudOption.Value,
                ListenOnly = false
            });

            connection.BaudRate = SelectedBaudOption.Value.ToString();
            await _settings.SaveAsync();
            ConnectionStatus = $"已切换到 {SelectedBaudOption.Display}，正在扫描节点...";
            await ScanAndMergeNodesAsync();
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"切换波特率失败: {ex.Message}";
            ShowMessage($"切换 CAN 波特率失败: {ex.Message}", MessageBoxImage.Error);
        }
        finally
        {
            IsConnectingBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunConnectionOperation))]
    private async Task ScanNodesAsync()
    {
        IsConnectingBusy = true;
        try
        {
            ConnectionStatus = "正在扫描节点...";
            await ScanAndMergeNodesAsync();
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"扫描失败: {ex.Message}";
            ShowMessage($"扫描节点失败: {ex.Message}", MessageBoxImage.Error);
        }
        finally
        {
            IsConnectingBusy = false;
        }
    }

    /// <summary>
    /// 让停留在 Bootloader 的设备退出（NMT 复位 + 结束烧写），随后重新扫描。
    /// 失败升级后电机检测不到时使用。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRunConnectionOperation))]
    private async Task RecoverBootloaderAsync()
    {
        IsConnectingBusy = true;
        try
        {
            var connection = _settings.Current.Connection;
            var activeBaud = Enum.TryParse<BaudRate>(connection.BaudRate, out var parsed)
                ? parsed
                : BaudRate.Baud500K;
            var activeConfig = new CanBusConfig
            {
                DeviceIndex = connection.DeviceIndex,
                Channel = connection.Channel,
                BaudRate = activeBaud,
                ListenOnly = false
            };

            var bootloaderNode = UseApplicationNodeForBootloader
                ? SelectedNode?.NodeId ?? BootloaderNodeId
                : BootloaderNodeId;

            ConnectionStatus = "正在发送 Bootloader 退出命令...";
            await _updateService.TryExitBootloaderAsync(
                bootloaderNode, ParseBootloaderBaud(), activeConfig,
                msg => Serilog.Log.Debug("[F503] {Message}", msg));

            ConnectionStatus = "已发送退出命令，正在重新扫描...";
            await ScanAndMergeNodesAsync();
        }
        catch (Exception ex)
        {
            ConnectionStatus = $"退出 Bootloader 失败: {ex.Message}";
            ShowMessage($"退出 Bootloader 失败: {ex.Message}", MessageBoxImage.Error);
        }
        finally
        {
            IsConnectingBusy = false;
        }
    }

    private async Task ScanAndMergeNodesAsync()
    {
        var ids = await _updateService.ScanNodesAsync(700);
        if (ids.Count == 0)
        {
            ConnectionStatus = $"未扫描到节点（当前 {SelectedBaudOption?.Display}）。若刚升级失败，设备可能停留在 Bootloader，请点『退出 Bootloader』或给电机断电重启";
            return;
        }

        foreach (var id in ids)
        {
            AddNode(id);
            var node = Nodes.First(n => n.NodeId == id);
            node.IsSelected = true;
        }

        SelectedNode ??= Nodes.FirstOrDefault(n => ids.Contains(n.NodeId));
        ConnectionStatus = $"扫描到 {ids.Count} 个节点（{SelectedBaudOption?.Display}）：{string.Join(", ", ids.Select(i => $"ID{i}"))}";
    }

    private bool CanRunConnectionOperation() => !IsOperationBusy;

    partial void OnSelectedReductionRatioChanged(string? value)
    {
        foreach (var node in Nodes)
            RefreshAutoParamFile(node);
    }

    partial void OnManualNodeIdChanged(byte value)
    {
        // 仅更新该站号的默认参数文件预览，不自动加入列表
        var resolution = _paramFileResolver.ResolveForStation(value, SelectedReductionRatio);
        var existing = Nodes.FirstOrDefault(n => n.NodeId == value);
        if (existing is not null && !existing.ParamFileIsManual)
            existing.ParamFilePath = resolution.MatchedFilePath;
    }

    public void AddNode(byte nodeId)
    {
        if (Nodes.Any(n => n.NodeId == nodeId)) return;

        var item = new NodeItem { NodeId = nodeId, IsSelected = true };
        item.PropertyChanged += OnNodeItemPropertyChanged;
        RefreshAutoParamFile(item);
        Nodes.Add(item);
        SelectedNode ??= item;
        RefreshSelectionState();
    }

    private void RefreshAutoParamFile(NodeItem node)
    {
        if (node.ParamFileIsManual) return;
        var resolution = _paramFileResolver.ResolveForStation(node.NodeId, SelectedReductionRatio);
        node.ParamFilePath = resolution.MatchedFilePath;
    }

    partial void OnIsAllSelectedChanged(bool value)
    {
        if (_syncingSelectAll) return;
        _syncingSelectAll = true;
        try
        {
            foreach (var node in Nodes)
                node.IsSelected = value;
        }
        finally
        {
            _syncingSelectAll = false;
        }
        RefreshSelectionState();
    }

    private void OnNodeItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeItem.IsSelected) && !_syncingSelectAll)
            RefreshSelectionState();
    }

    private void RefreshSelectionState()
    {
        var selectedCount = Nodes.Count(n => n.IsSelected);
        SelectionSummary = $"已勾选 {selectedCount} / {Nodes.Count} 个节点（支持多 ID 同时升级）";

        _syncingSelectAll = true;
        try
        {
            IsAllSelected = Nodes.Count > 0 && selectedCount == Nodes.Count;
        }
        finally
        {
            _syncingSelectAll = false;
        }

        UpdateCommand.NotifyCanExecuteChanged();
        ReadVersionCommand.NotifyCanExecuteChanged();
    }

    private void OnNodeStateChanged(byte nodeId, NmtState state)
    {
        _dispatcher.Invoke(() => AddNode(nodeId));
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
        var targets = GetTargetNodes();
        if (targets.Count == 0) return;

        IsConnectingBusy = true;
        try
        {
            var results = await Task.WhenAll(targets.Select(async node =>
                (Node: node, Version: await _updateService.ReadFirmwareVersionAsync(node.NodeId))));

            if (_disposed) return;

            _dispatcher.Invoke(() =>
            {
                var parts = new List<string>(results.Length);
                foreach (var (node, version) in results)
                {
                    if (version is null)
                    {
                        parts.Add("读取失败");
                    }
                    else
                    {
                        node.Version = version;
                        parts.Add(version);
                    }
                }
                VersionStatusText = $"固件版本: {string.Join("  ", parts)}";
            });
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _dispatcher.Invoke(() => VersionStatusText = $"固件版本: 读取异常 ({ex.Message})");
        }
        finally
        {
            IsConnectingBusy = false;
        }
    }

    private bool CanReadVersion() => !IsOperationBusy && GetTargetNodes().Count > 0;

    private List<NodeItem> GetTargetNodes()
    {
        var checkedNodes = Nodes.Where(n => n.IsSelected).ToList();
        if (checkedNodes.Count > 0) return checkedNodes;
        return SelectedNode != null ? [SelectedNode] : [];
    }

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        var targetNodes = Nodes.Where(n => n.IsSelected).ToList();
        if (targetNodes.Count == 0 || string.IsNullOrEmpty(FilePath)) return;

        var connection = _settings.Current.Connection;
        var activeBaud = Enum.TryParse<BaudRate>(connection.BaudRate, out var currentBaud)
            ? currentBaud
            : BaudRate.Baud500K;
        var activeConfig = new CanBusConfig
        {
            DeviceIndex = connection.DeviceIndex,
            Channel = connection.Channel,
            BaudRate = activeBaud,
            ListenOnly = false
        };

        var bootloaderNodeId = UseApplicationNodeForBootloader ? (byte?)null : BootloaderNodeId;
        var bootloaderBaud = ParseBootloaderBaud();
        var willSwitchBaud = bootloaderBaud.HasValue && bootloaderBaud.Value != activeBaud;
        // Bootloader 固定站号/需要切换波特率时，多轴必须逐台顺序升级（同时升级会争用 2 号）
        var sequentialF503 = !UseApplicationNodeForBootloader || willSwitchBaud;

        IsUpdating = true;
        foreach (var node in targetNodes)
        {
            node.Progress = 0;
            node.Status = "升级中...";
        }

        using var cts = new CancellationTokenSource();
        _operationCts = cts;

        try
        {
            var data = await File.ReadAllBytesAsync(FilePath, cts.Token);
            var isF503 = SelectedUpgradeType == UpgradeTypeF503;

            List<(byte NodeId, bool Success)> results;

            var useBroadcast = isF503 && targetNodes.Count > 1 && UseBroadcastUpgrade
                               && !UseApplicationNodeForBootloader;

            if (useBroadcast)
            {
                // 广播升级：所有 Bootloader 同站号，先全部切入 Bootloader，再同步擦写
                var ids = targetNodes.Select(n => n.NodeId).ToList();
                var pauseIds = Nodes.Where(n => !ids.Contains(n.NodeId))
                    .Select(n => n.NodeId)
                    .ToList();

                foreach (var node in targetNodes)
                {
                    node.Progress = 0;
                    node.Status = "广播升级中...";
                }

                var progress = new Progress<int>(p =>
                {
                    foreach (var node in targetNodes)
                        node.Progress = p;
                });

                var upgraded = await _updateService.UpdateF503FirmwareBroadcastAsync(
                    ids, data, progress, cts.Token,
                    trace: msg => Serilog.Log.Debug("[F503] {Message}", msg),
                    bootloaderNodeId: bootloaderNodeId,
                    bootloaderBaudRate: bootloaderBaud,
                    activeBusConfig: activeConfig,
                    pauseNodeIds: pauseIds);

                if (cts.IsCancellationRequested)
                    throw new OperationCanceledException(cts.Token);

                var ok = upgraded > 0;
                foreach (var node in targetNodes)
                    node.Status = ok ? "升级成功（广播）" : "升级失败";
                results = targetNodes.Select(n => (n.NodeId, ok)).ToList();
            }
            else if (isF503 && sequentialF503 && targetNodes.Count > 1)
            {
                // 逐台升级：每台完成后 Bootloader 会复位，再处理下一台
                results = new List<(byte NodeId, bool Success)>(targetNodes.Count);
                foreach (var node in targetNodes)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    node.Progress = 0;
                    node.Status = "升级中...";

                    // 暂停其它已发现节点，避免其报文干扰 Bootloader 阶段
                    var pauseNodeIds = Nodes.Where(n => n.NodeId != node.NodeId)
                        .Select(n => n.NodeId)
                        .ToList();

                    results.Add(await UpgradeSingleNodeAsync(
                        node, data, isF503, cts.Token, bootloaderNodeId, bootloaderBaud, activeConfig, pauseNodeIds));
                }
            }
            else
            {
                results = (await Task.WhenAll(targetNodes.Select(node => UpgradeSingleNodeAsync(
                    node, data, isF503, cts.Token, bootloaderNodeId, bootloaderBaud, activeConfig, null)))).ToList();
            }

            if (cts.IsCancellationRequested)
                throw new OperationCanceledException(cts.Token);

            if (_disposed) return;

            const string failureHint =
                "\n\n如反复失败请检查：\n" +
                "1. 先给目标电机断电重启后再升级；\n" +
                "2. 同一时间只能有一台电机停留在 Bootloader；\n" +
                "3. Bootloader 站号应为 2、波特率 500K（除非确认设备使用跟随应用参数）；\n" +
                "4. 失败后可点『退出 Bootloader』尝试恢复，仍检测不到请断电重启电机。";

            if (results.Count == 1)
            {
                var success = results[0].Success;
                var message = success ? "升级成功" : "升级失败" + failureHint;
                _dispatcher.Invoke(() => MessageBox.Show(message, "提示", MessageBoxButton.OK,
                    success ? MessageBoxImage.Information : MessageBoxImage.Error));
            }
            else
            {
                var succeeded = results.Where(r => r.Success).Select(r => r.NodeId).ToList();
                var failed = results.Where(r => !r.Success).Select(r => r.NodeId).ToList();
                var summary = failed.Count == 0
                    ? $"全部 {succeeded.Count} 个节点升级成功（ID: {string.Join(", ", succeeded)}）"
                    : $"多节点升级完成：成功 {succeeded.Count} 个，失败 {failed.Count} 个\n失败节点 ID: {string.Join(", ", failed)}{failureHint}";
                _dispatcher.Invoke(() => MessageBox.Show(summary, "提示", MessageBoxButton.OK,
                    failed.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning));
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var node in targetNodes.Where(n => n.Status == "升级中..."))
                node.Status = "已停止";
            if (!_disposed)
                _dispatcher.Invoke(() => MessageBox.Show("升级已停止", "提示", MessageBoxButton.OK, MessageBoxImage.Warning));
        }
        catch (Exception ex)
        {
            if (!_disposed)
                _dispatcher.Invoke(() => MessageBox.Show($"升级异常: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error));
        }
        finally
        {
            _operationCts = null;
            IsUpdating = false;
        }
    }

    private async Task<(byte NodeId, bool Success)> UpgradeSingleNodeAsync(
        NodeItem node, byte[] data, bool isF503, CancellationToken ct,
        byte? bootloaderNodeId, BaudRate? bootloaderBaud, CanBusConfig activeConfig,
        IReadOnlyList<byte>? pauseNodeIds)
    {
        try
        {
            var progress = new Progress<int>(p => _dispatcher.Invoke(() => node.Progress = p));
            var success = isF503
                ? await _updateService.UpdateF503FirmwareAsync(node.NodeId, data, progress, ct,
                    trace: msg => Serilog.Log.Debug("[F503] {Message}", msg),
                    bootloaderNodeId: bootloaderNodeId,
                    bootloaderBaudRate: bootloaderBaud,
                    activeBusConfig: activeConfig,
                    pauseNodeIds: pauseNodeIds)
                : await _updateService.UpdateFirmwareAsync(node.NodeId, data, progress, ct);

            _dispatcher.Invoke(() => node.Status = success ? "升级成功" : "升级失败");
            return (node.NodeId, success);
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() => node.Status = "已停止");
            return (node.NodeId, false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Firmware] 节点 {NodeId} 升级异常", node.NodeId);
            _dispatcher.Invoke(() => node.Status = $"异常: {ex.Message}");
            return (node.NodeId, false);
        }
    }

    private bool CanUpdate() => !IsOperationBusy && Nodes.Any(n => n.IsSelected) && !string.IsNullOrEmpty(FilePath);

    private BaudRate? ParseBootloaderBaud() => SelectedBootloaderBaud switch
    {
        "125K" => BaudRate.Baud125K,
        "250K" => BaudRate.Baud250K,
        "500K" => BaudRate.Baud500K,
        "1000K" => BaudRate.Baud1000K,
        _ => null
    };

    // ── F503 参数配置 ────────────────────────────────────────────────────────

    [RelayCommand]
    private void LoadManualStation()
    {
        AddNode(ManualNodeId);
        var node = Nodes.First(n => n.NodeId == ManualNodeId);
        node.IsSelected = true;
        RefreshAutoParamFile(node);
        SelectedNode = node;
    }

    [RelayCommand]
    private void BrowseParamFile(NodeItem? node)
    {
        NodeItem? target = node;
        if (target is null)
        {
            AddNode(ManualNodeId);
            target = Nodes.First(n => n.NodeId == ManualNodeId);
        }

        var resolution = _paramFileResolver.ResolveForStation(target.NodeId, SelectedReductionRatio);
        var initialDir = !string.IsNullOrWhiteSpace(target.ParamFilePath) && File.Exists(target.ParamFilePath)
            ? Path.GetDirectoryName(target.ParamFilePath)!
            : resolution.DefaultDirectory;

        var dlg = new OpenFileDialog
        {
            Title = $"选择站号 {target.NodeId} 的参数文件",
            Filter = "参数文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            InitialDirectory = Directory.Exists(initialDir) ? initialDir : AppContext.BaseDirectory
        };

        if (dlg.ShowDialog() == true)
        {
            target.ParamFilePath = dlg.FileName;
            target.ParamFileIsManual = true;
            target.Status = "已选定参数文件";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunParamOperation))]
    private async Task SendDirectionClearAsync()
    {
        var targets = Nodes.Where(n => n.IsSelected).ToList();
        if (targets.Count == 0)
        {
            ShowMessage("请先勾选至少一个 CAN 站号。");
            return;
        }

        IsParamBusy = true;
        using var cts = new CancellationTokenSource();
        _operationCts = cts;

        try
        {
            var results = await _paramService.SendDirectionClearAsync(
                targets.Select(n => n.NodeId).ToList(),
                SelectedDirection,
                onStatus: (nodeId, message) => _dispatcher.Invoke(() => UpdateNodeStatus(nodeId, message)),
                cts.Token);

            if (_disposed) return;
            var succeeded = results.Where(r => r.Success).Select(r => r.NodeId).ToList();
            var failed = results.Where(r => !r.Success).Select(r => $"站{r.NodeId}({r.Message})").ToList();
            ShowMessage(failed.Count == 0
                ? $"方向清除指令下发成功，站号：{string.Join(", ", succeeded)}"
                : $"成功：{string.Join(", ", succeeded)}\n失败：{string.Join("；", failed)}",
                failed.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            ShowMessage("方向清除已停止", MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            ShowMessage($"方向清除异常: {ex.Message}", MessageBoxImage.Error);
        }
        finally
        {
            _operationCts = null;
            IsParamBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunParamOperation))]
    private async Task ImportParametersAsync()
    {
        var targets = Nodes.Where(n => n.IsSelected).ToList();
        if (targets.Count == 0)
        {
            ShowMessage("请先勾选需要导入参数的 CAN 站号。");
            return;
        }

        var missing = targets
            .Where(n => string.IsNullOrWhiteSpace(n.ParamFilePath) || !File.Exists(n.ParamFilePath))
            .Select(n => n.NodeId)
            .ToList();
        if (missing.Count > 0)
        {
            ShowMessage($"站号 {string.Join(", ", missing)} 未匹配到有效参数文件，请先选择减速比或手动指定 CSV。", MessageBoxImage.Warning);
            return;
        }

        IsParamBusy = true;
        foreach (var node in targets)
        {
            node.Progress = 0;
            node.Status = "导入参数中...";
        }

        using var cts = new CancellationTokenSource();
        _operationCts = cts;

        try
        {
            var tasks = targets.Select(n => (n.NodeId, n.ParamFilePath!)).ToList();
            var results = await _paramService.ImportBatchAsync(
                tasks,
                onProgress: p => _dispatcher.Invoke(() =>
                {
                    var node = Nodes.FirstOrDefault(n => n.NodeId == p.NodeId);
                    if (node is null) return;
                    node.Progress = p.Percent;
                    node.Status = p.Message;
                }),
                cts.Token);

            if (_disposed) return;
            var succeeded = results.Where(r => r.Success).Select(r => r.NodeId).ToList();
            var failed = results.Where(r => !r.Success).Select(r => $"站{r.NodeId}({r.Message})").ToList();
            ShowMessage(failed.Count == 0
                ? $"多轴参数导入并保存完成，成功站号：{string.Join(", ", succeeded)}"
                : $"成功：{string.Join(", ", succeeded)}\n失败：{string.Join("；", failed)}",
                failed.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            foreach (var node in targets.Where(n => n.Status.StartsWith("写入") || n.Status.StartsWith("导入")))
                node.Status = "已停止";
            ShowMessage("参数导入已停止", MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            ShowMessage($"参数导入异常: {ex.Message}", MessageBoxImage.Error);
        }
        finally
        {
            _operationCts = null;
            IsParamBusy = false;
        }
    }

    private bool CanRunParamOperation() => IsF503Selected && !IsOperationBusy;

    private void UpdateNodeStatus(byte nodeId, string message)
    {
        var node = Nodes.FirstOrDefault(n => n.NodeId == nodeId);
        if (node is not null)
            node.Status = message;
    }

    private void ShowMessage(string message, MessageBoxImage icon = MessageBoxImage.Information)
    {
        if (_disposed) return;
        _dispatcher.Invoke(() => MessageBox.Show(message, "提示", MessageBoxButton.OK, icon));
    }

    [RelayCommand(CanExecute = nameof(CanStopOperation))]
    private void StopUpgrade() => _operationCts?.Cancel();

    private bool CanStopOperation() => IsOperationBusy;

    public void Dispose()
    {
        _disposed = true;
        _operationCts?.Cancel();
        foreach (var node in Nodes)
            node.PropertyChanged -= OnNodeItemPropertyChanged;
        _canBus.FrameReceived -= OnFrameReceived;
        _nmtService.NodeStateChanged -= OnNodeStateChanged;
    }
}
