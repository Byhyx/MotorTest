using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

public partial class ZeroAllNodeItem : ObservableObject
{
    private readonly MotorControlViewModel _motorControl;

    public byte NodeId { get; }
    public string NodeIdText => $"0x{NodeId:X2}";

    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _positionText;

    public ZeroAllNodeItem(byte nodeId, MotorControlViewModel motorControl)
    {
        NodeId = nodeId;
        _motorControl = motorControl;
        _positionText = FormatPosition();
        _motorControl.PropertyChanged += OnMotorControlPropertyChanged;
    }

    private string FormatPosition()
        => _motorControl.HasRealtimeData ? _motorControl.UserPosition.ToString() : "---";

    private void OnMotorControlPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MotorControlViewModel.UserPosition)
            or nameof(MotorControlViewModel.HasRealtimeData))
        {
            PositionText = FormatPosition();
        }
    }

    public void Detach() => _motorControl.PropertyChanged -= OnMotorControlPropertyChanged;
}

public partial class ZeroAllViewModel : ObservableObject, IDisposable
{
    private const string WriteOwner = "ZeroAll.RecordZero";

    private readonly IMotorControllerFactory _motorFactory;
    private readonly INodeCommandBroker _broker;
    private bool _disposed;

    public ObservableCollection<ZeroAllNodeItem> Nodes { get; } = [];

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _selectionSummary = string.Empty;

    public ZeroAllViewModel(
        INodeWorkspaceManager workspaceManager,
        IMotorControllerFactory motorFactory,
        INodeCommandBroker broker)
    {
        _motorFactory = motorFactory;
        _broker = broker;

        var onlineNodes = workspaceManager.Workspaces
            .Where(w => w.NodeId > 0 && w.IsOnline)
            .OrderBy(w => w.NodeId);
        foreach (var workspace in onlineNodes)
        {
            var item = new ZeroAllNodeItem(workspace.NodeId, workspace.MotorControl);
            item.PropertyChanged += OnItemPropertyChanged;
            Nodes.Add(item);
        }

        StatusText = Nodes.Count == 0
            ? "当前没有在线节点"
            : $"共 {Nodes.Count} 个在线节点";
        RefreshSelectionSummary();
    }

    partial void OnIsBusyChanged(bool value)
    {
        SelectAllCommand.NotifyCanExecuteChanged();
        InvertSelectionCommand.NotifyCanExecuteChanged();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private bool CanEditSelection() => !IsBusy;

    private bool CanConfirm() => !IsBusy;

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ZeroAllNodeItem.IsSelected))
            RefreshSelectionSummary();
    }

    private void RefreshSelectionSummary()
    {
        var selected = Nodes.Count(n => n.IsSelected);
        SelectionSummary = $"已勾选 {selected} / {Nodes.Count} 个节点";
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void SelectAll()
    {
        foreach (var node in Nodes)
            node.IsSelected = true;
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void InvertSelection()
    {
        foreach (var node in Nodes)
            node.IsSelected = !node.IsSelected;
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        var selected = Nodes.Where(n => n.IsSelected).OrderBy(n => n.NodeId).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("请至少选择一个回零轴。", "记录全部零点",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(
            "是否确认记录当前位置为零点？",
            "确认记录零点",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        IsBusy = true;
        try
        {
            var succeeded = new List<byte>();
            var failed = new List<(byte NodeId, string Reason)>();
            for (int i = 0; i < selected.Count; i++)
            {
                var node = selected[i];
                StatusText = $"正在记录零点：0x{node.NodeId:X2}（{i + 1}/{selected.Count}）...";
                var (success, reason) = await RecordZeroAsync(node.NodeId);
                if (success)
                    succeeded.Add(node.NodeId);
                else
                    failed.Add((node.NodeId, reason));
            }

            var summary = BuildSummary(succeeded, failed);
            StatusText = failed.Count == 0
                ? $"已完成：成功 {succeeded.Count} 个节点"
                : $"已完成：成功 {succeeded.Count} 个，失败 {failed.Count} 个";
            MessageBox.Show(summary, "记录零点完成", MessageBoxButton.OK,
                failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<(bool Success, string Reason)> RecordZeroAsync(byte nodeId)
    {
        if (!_broker.TryAcquire(nodeId, NodeTaskKind.Write, WriteOwner, out var lease) || lease is null)
        {
            var busyOwner = _broker.GetOwner(nodeId, NodeTaskKind.Write);
            return (false, string.IsNullOrWhiteSpace(busyOwner)
                ? "节点正忙（写占用）"
                : $"节点正忙（{busyOwner}）");
        }

        using (lease)
        {
            IMotorController? controller = null;
            try
            {
                controller = _motorFactory.Create(nodeId);
                var ok = await controller.HomingSetCurrentAsync();
                return ok ? (true, string.Empty) : (false, "记录零点指令失败");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
            finally
            {
                (controller as IDisposable)?.Dispose();
            }
        }
    }

    private static string BuildSummary(List<byte> succeeded, List<(byte NodeId, string Reason)> failed)
    {
        var sb = new StringBuilder();
        if (succeeded.Count > 0)
            sb.AppendLine($"成功：{string.Join(", ", succeeded.Select(id => $"0x{id:X2}"))}");
        if (failed.Count > 0)
        {
            sb.AppendLine("失败：");
            foreach (var (nodeId, reason) in failed)
                sb.AppendLine($"  0x{nodeId:X2}：{reason}");
        }
        if (failed.Count == 0)
            sb.AppendLine("全部选中节点已记录当前位置为零点。");
        return sb.ToString().TrimEnd();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var node in Nodes)
        {
            node.PropertyChanged -= OnItemPropertyChanged;
            node.Detach();
        }
    }
}
