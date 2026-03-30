using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;
using MotorTester.Wpf.Concurrency;

namespace MotorTester.Wpf.ViewModels;

/// <summary>参数读取状态</summary>
public enum ReadStatus { Unknown, Ok, Failed }

/// <summary>参数表中的一行（含当前值）</summary>
public partial class ParameterItem : ObservableObject
{
    public ParameterDefinition Definition { get; }

    [ObservableProperty] private string     _currentValue = "-";
    [ObservableProperty] private bool       _isEditing;
    [ObservableProperty] private ReadStatus _readStatus = ReadStatus.Unknown;

    // 记录上次成功写入的值，写入失败时用于回滚
    private string _committedValue = "-";

    public string Address     => Definition.AddressText;
    public string Name        => Definition.Name;
    public string EffectText  => Definition.Effect == ParameterEffect.PowerCycle ? "重新上电" : "立即生效";
    public string AccessText  => Definition.Access switch
    {
        ParameterAccess.ReadOnly  => "R",
        ParameterAccess.WriteOnly => "W",
        _                         => "R/W"
    };
    public string RangeText   => (Definition.MinValue, Definition.MaxValue) switch
    {
        (not null, not null) => $"{Definition.MinValue}~{Definition.MaxValue}",
        (not null, null)     => $"≥{Definition.MinValue}",
        (null, not null)     => $"≤{Definition.MaxValue}",
        _                    => "-"
    };
    public string DefaultText => Definition.DefaultValue?.ToString() ?? "-";
    public string Unit        => Definition.Unit;
    public string Remark      => Definition.Remark;
    public bool   CanWrite    => Definition.Access != ParameterAccess.ReadOnly;
    public bool   CanRead     => Definition.Access != ParameterAccess.WriteOnly;

    public ParameterItem(ParameterDefinition def) => Definition = def;

    /// <summary>读取成功后调用，同步 committedValue</summary>
    public void SetReadValue(string value)
    {
        CurrentValue    = value;
        _committedValue = value;
        ReadStatus      = ReadStatus.Ok;
    }

    /// <summary>标记读取失败</summary>
    public void SetReadFailed()
    {
        CurrentValue = "读取失败";
        ReadStatus   = ReadStatus.Failed;
    }

    /// <summary>写入成功后调用，更新 committedValue</summary>
    public void CommitWrite(string value)
    {
        CurrentValue    = value;
        _committedValue = value;
    }

    /// <summary>写入失败时回滚到上次成功的值</summary>
    public void RollbackWrite() => CurrentValue = _committedValue;
}

public partial class ParameterViewModel : ObservableObject
{

    private readonly ParameterService _service;
    private readonly IUiDispatcher    _dispatcher;
    private readonly INodeCommandBroker _broker;
    private readonly IMotorControllerFactory _factory;
    private readonly ITpdoConfigurator _tpdoConfig;
    private readonly IRpdoConfigurator _rpdoConfig;
    private readonly ISdoClient _sdo;
    private readonly INmtService _nmt;

    [ObservableProperty] private string _nodeIdInput = "1";
    [ObservableProperty] private string _statusText  = "就绪";
    [ObservableProperty] private int    _progress;
    [ObservableProperty] private int    _progressMax = 1;
    [ObservableProperty] private bool   _isBusy;
    [ObservableProperty] private string _filterText  = "";

    private byte _nodeId = 1;
    private CancellationTokenSource? _cts;

    public ObservableCollection<ParameterItem> Items { get; } = [];

    public ParameterViewModel(
        ParameterService service,
        IUiDispatcher dispatcher,
        INodeCommandBroker broker,
        IMotorControllerFactory factory,
        ITpdoConfigurator tpdoConfig,
        IRpdoConfigurator rpdoConfig,
        ISdoClient sdo,
        INmtService nmt)
    {
        _service    = service;
        _dispatcher = dispatcher;
        _broker     = broker;
        _factory    = factory;
        _tpdoConfig = tpdoConfig;
        _rpdoConfig = rpdoConfig;
        _sdo        = sdo;
        _nmt        = nmt;
        LoadDefinitions(ParameterRegistry.Current);
    }

    private void LoadDefinitions(IReadOnlyList<ParameterDefinition> defs)
    {
        Items.Clear();
        foreach (var d in defs)
            Items.Add(new ParameterItem(d));
    }

    // ── 节点切换 ────────────────────────────────────────────

    [RelayCommand]
    private void ApplyNodeId()
    {
        var input = NodeIdInput.Trim();
        bool ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(input[2..], System.Globalization.NumberStyles.HexNumber, null, out _nodeId)
            : byte.TryParse(input, out _nodeId);
        StatusText = ok && _nodeId > 0 ? $"节点 0x{_nodeId:X2}" : "节点 ID 无效";
    }

    /// <summary>由外部（MainViewModel）统一设置节点 ID</summary>
    public void SetNodeId(byte nodeId)
    {
        _nodeId    = nodeId;
        NodeIdInput = nodeId.ToString();
        StatusText  = $"节点 0x{nodeId:X2}";
    }

    // ── 批量读取 ─────────────────────────────────────────────

    [RelayCommand]
    private async Task ReadAllAsync()
    {
        if (IsBusy) return;
        if (!TryAcquire(NodeTaskKind.Read, "Parameter.ReadAll", out var readLease))
            return;

        using var _ = readLease;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        ProgressMax = Items.Count;
        Progress    = 0;

        var progress = new Progress<ParameterProgress>(p =>
        {
            _dispatcher.Invoke(() =>
            {
                Progress   = p.Current;
                StatusText = $"正在读取 {p.Current}/{p.Total}  {p.ParameterName}";
            });
        });

        try
        {
            var defs = Items.Where(i => i.CanRead).Select(i => i.Definition).ToList();
            var values = await _service.ReadAllAsync(_nodeId, defs, progress, _cts.Token);
            _dispatcher.Invoke(() =>
            {
                int failCount = 0;
                foreach (var item in Items)
                {
                    if (!item.CanRead) continue;
                    var key = (item.Definition.Index, item.Definition.SubIndex);
                    if (values.TryGetValue(key, out var v) && v.HasValue)
                        item.SetReadValue(v.Value.ToString());
                    else
                    {
                        item.SetReadFailed();
                        failCount++;
                    }
                }
                StatusText = failCount == 0
                    ? $"读取完成，共 {defs.Count} 条"
                    : $"读取完成，{defs.Count - failCount} 条成功，{failCount} 条失败（红色标记）";
            });
        }
        catch (OperationCanceledException)
        {
            _dispatcher.Invoke(() => StatusText = "已取消");
        }
        catch (Exception ex)
        {
            _dispatcher.Invoke(() => StatusText = $"读取出错: {ex.Message}");
        }
        finally
        {
            _dispatcher.Invoke(() => IsBusy = false);
        }
    }

    [RelayCommand]
    private void CancelRead()
    {
        _cts?.Cancel();
    }

    // ── 单条写入 ─────────────────────────────────────────────

    /// <summary>由 View 在 Enter 确认后调用</summary>
    public async Task WriteItemAsync(ParameterItem item, string newValue)
    {
        if (!item.CanWrite) return;
        if (!TryAcquire(NodeTaskKind.Write, "Parameter.WriteItem", out var writeLease))
            return;

        using var _ = writeLease;
        if (!long.TryParse(newValue, out long v) && !TryParseHex(newValue, out v))
        {
            StatusText = $"值无效: {newValue}";
            item.RollbackWrite();
            return;
        }

        StatusText = $"正在写入 {item.Name} = {v}...";
        bool ok = await _service.WriteAsync(_nodeId, item.Definition, v);
        _dispatcher.Invoke(() =>
        {
            if (ok)
            {
                item.CommitWrite(v.ToString());
                StatusText = $"写入成功: {item.Name} = {v}";
            }
            else
            {
                item.RollbackWrite();
                StatusText = $"写入失败: {item.Name}，已恢复原值";
            }
        });
    }

    // ── 导出 CSV ─────────────────────────────────────────────

    [RelayCommand]
    private void ExportCsv(string filePath)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("地址,名称,当前值,生效方式,权限,范围,默认值,单位,备注");
            foreach (var item in Items)
            {
                var fields = new[]
                {
                    item.Address,
                    item.Name,
                    item.CurrentValue,
                    item.EffectText,
                    item.AccessText,
                    item.RangeText,
                    item.DefaultText,
                    item.Unit,
                    item.Remark
                };

                sb.AppendLine(string.Join(",", fields.Select(EscapeCsvField)));
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            StatusText = $"已导出 {Items.Count} 条参数到 {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败: {ex.Message}";
        }
    }

    // ── 保存 FLASH ───────────────────────────────────────────

    [RelayCommand]
    private async Task SaveFlashAsync()
    {
        if (!TryAcquire(NodeTaskKind.Write, "Parameter.SaveFlash", out var writeLease))
            return;

        using var _ = writeLease;
        StatusText = "正在保存参数到 FLASH...";
        try
        {
            // 写入 0x73617665 ("save")
            var data = BitConverter.GetBytes(0x65766173u);
            var r = await _service.Sdo.WriteAsync(_nodeId, MotorTester.Core.Protocols.Cia402ObjectDictionary.Vendor.SaveParameters, data);
            StatusText = r.Success ? "FLASH 保存成功" : "FLASH 保存失败";
        }
        catch (Exception ex)
        {
            StatusText = $"FLASH 保存出错: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ClearPdoAsync()
    {
        if (!TryAcquire(NodeTaskKind.Write, "Parameter.ClearPdo", out var writeLease))
            return;

        using var _ = writeLease;
        StatusText = "正在清除 PDO 配置...";
        try
        {
            var motor = _factory.Create(_nodeId);
            bool ok = await motor.ClearPdoConfigAsync();
            StatusText = ok ? "PDO 配置已清除" : "PDO 配置清除失败";
        }
        catch (Exception ex)
        {
            StatusText = $"PDO 配置清除出错: {ex.Message}";
        }
    }

    // ── 导入 EDS ─────────────────────────────────────────────

    [RelayCommand]
    private void ImportEds(string filePath)
    {
        try
        {
            var defs = EdsParser.Parse(filePath);
            ParameterRegistry.Replace(defs);
            LoadDefinitions(defs);
            StatusText = $"EDS 导入成功，共 {defs.Count} 条参数";
        }
        catch (Exception ex)
        {
            StatusText = $"EDS 导入失败: {ex.Message}";
        }
    }

    // ── PDO 配置 ─────────────────────────────────────────────

    [RelayCommand]
    private void OpenPdoConfig()
    {
        var edsDefinitions = ParameterRegistry.IsImportedFromEds ? ParameterRegistry.Current : null;
        var vm = new PdoConfigViewModel(_tpdoConfig, _rpdoConfig, _sdo, _nmt, _nodeId, edsDefinitions);
        var dialog = new MotorTester.Wpf.Views.PdoConfigDialog { DataContext = vm, Owner = System.Windows.Application.Current.MainWindow };
        dialog.ShowDialog();
    }

    private static bool TryParseHex(string s, out long value)
    {
        value = 0;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        return false;
    }

    private static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        string escaped = value.Replace("\"", "\"\"");
        return escaped.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? $"\"{escaped}\""
            : escaped;
    }

    private bool TryAcquire(NodeTaskKind kind, string owner, out IDisposable lease)
    {
        lease = null!;
        if (_broker.TryAcquire(_nodeId, kind, owner, out var rawLease) && rawLease is not null)
        {
            lease = rawLease;
            return true;
        }

        var busyOwner = _broker.GetOwner(_nodeId, kind);
        StatusText = TaskLogger.FormatAcquireFailed(_nodeId, owner, kind, busyOwner);
        return false;
    }
}
