using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Parameters;

namespace MotorTester.Wpf.ViewModels;

/// <summary>参数表中的一行（含当前值）</summary>
public partial class ParameterItem : ObservableObject
{
    public ParameterDefinition Definition { get; }

    [ObservableProperty] private string _currentValue = "-";
    [ObservableProperty] private bool   _isEditing;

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
    public bool   CanWrite    => Definition.Access != ParameterAccess.ReadOnly;

    public ParameterItem(ParameterDefinition def) => Definition = def;
}

public partial class ParameterViewModel : ObservableObject
{
    private readonly ParameterService _service;
    private readonly IUiDispatcher    _dispatcher;

    [ObservableProperty] private string _nodeIdInput = "1";
    [ObservableProperty] private string _statusText  = "就绪";
    [ObservableProperty] private int    _progress;
    [ObservableProperty] private int    _progressMax = 1;
    [ObservableProperty] private bool   _isBusy;
    [ObservableProperty] private string _filterText  = "";

    private byte _nodeId = 1;
    private CancellationTokenSource? _cts;

    public ObservableCollection<ParameterItem> Items { get; } = [];

    public ParameterViewModel(ParameterService service, IUiDispatcher dispatcher)
    {
        _service    = service;
        _dispatcher = dispatcher;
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

    // ── 批量读取 ─────────────────────────────────────────────

    [RelayCommand]
    private async Task ReadAllAsync()
    {
        if (IsBusy) return;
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
            var defs = Items.Select(i => i.Definition).ToList();
            var values = await _service.ReadAllAsync(_nodeId, defs, progress, _cts.Token);
            _dispatcher.Invoke(() =>
            {
                foreach (var item in Items)
                {
                    if (values.TryGetValue(item.Definition.Index, out var v))
                        item.CurrentValue = v.HasValue ? v.Value.ToString() : "读取失败";
                }
                StatusText = $"读取完成，共 {Items.Count} 条";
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

    /// <summary>由 View 在单元格编辑完成后调用</summary>
    public async Task WriteItemAsync(ParameterItem item, string newValue)
    {
        if (!item.CanWrite) return;
        if (!long.TryParse(newValue, out long v) &&
            !TryParseHex(newValue, out v))
        {
            StatusText = $"值无效: {newValue}";
            return;
        }

        StatusText = $"正在写入 {item.Name} = {v}...";
        bool ok = await _service.WriteAsync(_nodeId, item.Definition, v);
        _dispatcher.Invoke(() =>
        {
            if (ok)
            {
                item.CurrentValue = v.ToString();
                StatusText = $"写入成功: {item.Name} = {v}";
            }
            else
            {
                StatusText = $"写入失败: {item.Name}";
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
            sb.AppendLine("地址,名称,当前值,生效方式,权限,范围,默认值,单位");
            foreach (var item in Items)
                sb.AppendLine($"{item.Address},{item.Name},{item.CurrentValue}," +
                              $"{item.EffectText},{item.AccessText},{item.RangeText}," +
                              $"{item.DefaultText},{item.Unit}");
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            StatusText = $"已导出 {Items.Count} 条参数到 {Path.GetFileName(filePath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败: {ex.Message}";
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

    private static bool TryParseHex(string s, out long value)
    {
        value = 0;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out value);
        return false;
    }
}
