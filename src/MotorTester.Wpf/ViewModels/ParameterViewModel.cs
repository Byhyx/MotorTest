using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Data;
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

public partial class ParameterCategoryGroup
{
    public string Name { get; }
    public bool IsSearchGroup { get; init; }
    public ObservableCollection<ParameterItem> Items { get; } = [];
    public ICollectionView ItemsView { get; }

    public ParameterCategoryGroup(string name)
    {
        Name = name;
        ItemsView = CollectionViewSource.GetDefaultView(Items);
    }
}

public partial class ParameterViewModel : ObservableObject
{
    private static readonly string[] CategoryOrder =
    [
        "基础与电机",
        "增益与滤波",
        "运动控制",
        "通信",
        "保护与报警",
        "抱闸/IO/其他",
    ];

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
    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private bool _isServoPageSelected = true;
    [ObservableProperty] private bool _isExternalSettingsPageSelected;

    partial void OnIsServoPageSelectedChanged(bool value)
    {
        if (value) IsExternalSettingsPageSelected = false;
    }

    partial void OnIsExternalSettingsPageSelectedChanged(bool value)
    {
        if (value) IsServoPageSelected = false;
    }

    private byte _nodeId = 1;
    private CancellationTokenSource? _cts;
    private readonly ParameterCategoryGroup _searchGroup =
        new("搜索结果") { IsSearchGroup = true };
    private bool _isSearchActive;
    private int _lastCategoryTabIndex;

    public bool IsSearchActive => _isSearchActive;

    public ObservableCollection<ParameterItem> Items { get; } = [];
    public ObservableCollection<ParameterCategoryGroup> Categories { get; } = [];
    public ModbusViewModel ModbusVm { get; }

    public ParameterViewModel(
        ParameterService service,
        IUiDispatcher dispatcher,
        INodeCommandBroker broker,
        IMotorControllerFactory factory,
        ITpdoConfigurator tpdoConfig,
        IRpdoConfigurator rpdoConfig,
        ISdoClient sdo,
        INmtService nmt,
        ModbusViewModel modbusVm)
    {
        _service    = service;
        _dispatcher = dispatcher;
        _broker     = broker;
        _factory    = factory;
        _tpdoConfig = tpdoConfig;
        _rpdoConfig = rpdoConfig;
        _sdo        = sdo;
        _nmt        = nmt;
        ModbusVm    = modbusVm;

        foreach (var name in CategoryOrder)
        {
            var group = new ParameterCategoryGroup(name);
            Categories.Add(group);
        }

        LoadDefinitions(ParameterRegistry.Current);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (!_isSearchActive && value >= 0 && value < Categories.Count)
            _lastCategoryTabIndex = value;
    }

    partial void OnFilterTextChanged(string value)
    {
        UpdateSearchResults();
    }

    private void UpdateSearchResults()
    {
        var keyword = FilterText.Trim();
        if (keyword.Length == 0)
        {
            if (!_isSearchActive)
                return;

            var searchIndex = Categories.IndexOf(_searchGroup);
            var wasOnSearchTab = SelectedTabIndex == searchIndex;
            var restoreIndex = Math.Clamp(_lastCategoryTabIndex, 0, Math.Max(0, Categories.Count - 2));
            Categories.Remove(_searchGroup);
            _isSearchActive = false;
            if (wasOnSearchTab)
                SelectedTabIndex = restoreIndex;
            return;
        }

        if (!_isSearchActive)
        {
            _lastCategoryTabIndex = SelectedTabIndex >= 0 && SelectedTabIndex < Categories.Count
                ? SelectedTabIndex
                : 0;
            Categories.Add(_searchGroup);
            _isSearchActive = true;
        }

        _searchGroup.Items.Clear();
        foreach (var item in Items)
        {
            if (MatchesSearch(item, keyword))
                _searchGroup.Items.Add(item);
        }
        SelectedTabIndex = Categories.IndexOf(_searchGroup);
    }

    private static bool MatchesSearch(ParameterItem item, string keyword)
    {
        var definition = item.Definition;
        var fullAddress = definition.SubIndex == 0
            ? $"{item.Address}/0x00"
            : item.Address;
        return fullAddress.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || item.Address.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || item.Remark.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    private void LoadDefinitions(IReadOnlyList<ParameterDefinition> defs)
    {
        Items.Clear();
        foreach (var group in Categories)
            group.Items.Clear();

        foreach (var d in defs.OrderBy(d => d.Index).ThenBy(d => d.SubIndex))
        {
            var item = new ParameterItem(d);
            Items.Add(item);
            var category = CategoryOrder.Contains(d.Category) ? d.Category : CategoryOrder[^1];
            Categories.First(g => g.Name == category).Items.Add(item);
        }

        UpdateSearchResults();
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

    // ── 单条读取 ─────────────────────────────────────────────

    [RelayCommand]
    public async Task ReadItemAsync(ParameterItem? item)
    {
        if (item is null || !item.CanRead) return;
        if (!TryAcquire(NodeTaskKind.Read, "Parameter.ReadItem", out var readLease))
            return;

        using var _ = readLease;
        StatusText = $"正在读取 {item.Name}...";
        try
        {
            var v = await _service.ReadAsync(_nodeId, item.Definition);
            _dispatcher.Invoke(() =>
            {
                if (v.HasValue)
                {
                    item.SetReadValue(v.Value.ToString());
                    StatusText = $"读取成功: {item.Name} = {v.Value}";
                }
                else
                {
                    item.SetReadFailed();
                    StatusText = $"读取失败: {item.Name}";
                }
            });
        }
        catch (Exception ex)
        {
            _dispatcher.Invoke(() => StatusText = $"读取出错: {ex.Message}");
        }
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
            sb.AppendLine("地址,值,名称");
            foreach (var item in Items)
            {
                var fields = new[]
                {
                    FormatAddress(item.Definition.Index, item.Definition.SubIndex),
                    item.CurrentValue,
                    item.Name,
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

    // ── 导入参数 CSV（HJ14 模板格式）──────────────────────────

    [RelayCommand]
    private async Task ImportCsvAsync(string filePath)
    {
        if (IsBusy) return;
        if (!TryAcquire(NodeTaskKind.Write, "Parameter.ImportCsv", out var writeLease))
            return;

        using var _ = writeLease;
        IsBusy = true;

        try
        {
            var allRows = ParseParameterCsvRows(filePath);
            if (allRows.Count == 0)
            {
                StatusText = "导入失败: CSV 中没有有效参数行";
                return;
            }

            // 零点偏移值(0x2006)由电机找零过程维护，参数导入时跳过，避免覆盖已学习零点。
            var skippedZeroOffset = allRows.Count(r => r.Index == 0x2006);
            // 导入文件允许是参数全集的子集；同地址重复时按最后一行生效。
            var rows = allRows
                .Where(r => r.Index != 0x2006)
                .GroupBy(r => (r.Index, r.SubIndex))
                .Select(g => g.Last())
                .ToList();
            if (rows.Count == 0)
            {
                StatusText = "导入失败: CSV 中没有可导入参数行（已跳过 0x2006 零点偏移值）";
                return;
            }

            ProgressMax = rows.Count;
            Progress = 0;

            var itemMap = Items
                .GroupBy(i => (i.Definition.Index, i.Definition.SubIndex))
                .ToDictionary(g => g.Key, g => g.First());
            int success = 0;
            int writeFail = 0;
            int invalidValue = 0;
            int notFound = 0;
            int readOnly = 0;
            var writeFailAddresses = new List<string>();
            var invalidValueAddresses = new List<string>();
            var notFoundAddresses = new List<string>();

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                Progress = i + 1;
                var address = FormatAddress(row.Index, row.SubIndex);
                StatusText = $"正在导入 {i + 1}/{rows.Count}  0x{row.Index:X4}";

                if (!itemMap.TryGetValue((row.Index, row.SubIndex), out var item))
                {
                    notFound++;
                    notFoundAddresses.Add(address);
                    continue;
                }

                if (!item.CanWrite)
                {
                    readOnly++;
                    continue;
                }

                if (!TryParseImportValue(row.ValueText, out var value))
                {
                    invalidValue++;
                    invalidValueAddresses.Add(address);
                    continue;
                }

                bool ok = await _service.WriteAsync(_nodeId, item.Definition, value);
                if (!ok)
                {
                    writeFail++;
                    writeFailAddresses.Add(address);
                    continue;
                }

                item.CommitWrite(value.ToString(CultureInfo.InvariantCulture));
                item.ReadStatus = ReadStatus.Ok;
                success++;
            }

            StatusText = $"导入完成: 导入项 {rows.Count}，成功 {success}。"
                + $"写入失败({writeFail})[{FormatAddressList(writeFailAddresses)}]；"
                + $"值无效({invalidValue})[{FormatAddressList(invalidValueAddresses)}]；"
                + $"未匹配({notFound})[{FormatAddressList(notFoundAddresses)}]；"
                + $"只读跳过 {readOnly}。未导入的其他参数保持不变"
                + (skippedZeroOffset > 0 ? $"（已跳过 0x2006 零点偏移值 {skippedZeroOffset} 项）" : "");
        }
        catch (Exception ex)
        {
            StatusText = $"导入失败: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
            ProgressMax = 1;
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
        var vm = new PdoConfigViewModel(_tpdoConfig, _rpdoConfig, _sdo, _nmt, _factory, _nodeId, edsDefinitions);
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

    private readonly record struct ParameterCsvRow(ushort Index, byte SubIndex, string ValueText);

    private static List<ParameterCsvRow> ParseParameterCsvRows(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidDataException("导入路径为空");
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV 文件不存在: {filePath}");

        var lines = ReadAllLinesWithEncodingFallback(filePath)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        if (lines.Count < 2)
            throw new InvalidDataException("CSV 至少需要表头和 1 行数据");

        var header = ParseCsvLine(lines[0]).Select(NormalizeHeader).ToArray();
        int addrCol = FindHeaderColumn(header, "地址", "address");
        int valueCol = FindHeaderColumn(header, "值", "value");
        if (addrCol < 0 || valueCol < 0)
            throw new InvalidDataException("CSV 表头必须包含“地址”和“值”列");

        var rows = new List<ParameterCsvRow>();
        for (int i = 1; i < lines.Count; i++)
        {
            var cols = ParseCsvLine(lines[i]);
            string addressText = GetColumn(cols, addrCol).Trim();
            string valueText = GetColumn(cols, valueCol).Trim();

            if (string.IsNullOrWhiteSpace(addressText))
                continue;

            if (!TryParseAddress(addressText, out ushort index, out byte subIndex))
                continue;

            rows.Add(new ParameterCsvRow(index, subIndex, valueText));
        }

        return rows;
    }

    private static bool TryParseImportValue(string text, out long value)
    {
        text = text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return false;
        }

        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseAddress(string text, out ushort index, out byte subIndex)
    {
        index = 0;
        subIndex = 0;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var normalized = text.Trim().Replace("：", ":").Replace("/", ":");
        var parts = normalized.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
            return false;

        if (!TryParseAddressPart(parts[0], out var idx) || idx > ushort.MaxValue)
            return false;

        if (parts.Length == 2)
        {
            if (!TryParseAddressPart(parts[1], out var sub) || sub > byte.MaxValue)
                return false;
            subIndex = (byte)sub;
        }

        index = (ushort)idx;
        return true;
    }

    private static bool TryParseAddressPart(string text, out uint value)
    {
        value = 0;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        // 地址字段默认按十六进制解析（兼容 HJ14 模板中的 2002/605A 写法）
        if (uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            return true;

        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static int FindHeaderColumn(string[] header, params string[] aliases)
    {
        for (int i = 0; i < header.Length; i++)
        {
            if (aliases.Any(a => header[i].Equals(a, StringComparison.OrdinalIgnoreCase)))
                return i;
        }
        return -1;
    }

    private static string NormalizeHeader(string text)
        => text.Trim().TrimStart('\uFEFF', '\u200B', '\u2060', '\u0000');

    private static string GetColumn(string[] cols, int index)
        => index >= 0 && index < cols.Length ? cols[index] : "";

    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        fields.Add(current.ToString());
        return fields.ToArray();
    }

    private static string[] ReadAllLinesWithEncodingFallback(string filePath)
    {
        var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
            return [];

        if (TryDecode(bytes, utf8Strict, out var utf8Text))
            return SplitLines(utf8Text);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb18030 = Encoding.GetEncoding("GB18030");
        if (TryDecode(bytes, gb18030, out var gbText))
            return SplitLines(gbText);

        return File.ReadAllLines(filePath, Encoding.UTF8);
    }

    private static bool TryDecode(byte[] bytes, Encoding encoding, out string text)
    {
        try
        {
            text = encoding.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    private static string[] SplitLines(string text)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    private static string FormatAddress(ushort index, byte subIndex)
        => subIndex == 0 ? $"{index:x4}" : $"{index:x4}:{subIndex:x2}";

    private static string FormatAddressList(IReadOnlyList<string> addresses, int maxShow = 10)
    {
        if (addresses.Count == 0)
            return "无";

        var unique = addresses
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unique.Count == 0)
            return "无";

        if (unique.Count <= maxShow)
            return string.Join("/", unique);

        return $"{string.Join("/", unique.Take(maxShow))}...等{unique.Count}个";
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
