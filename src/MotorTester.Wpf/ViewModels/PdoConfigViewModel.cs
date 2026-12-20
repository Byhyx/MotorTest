using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Parameters;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.ViewModels;

public partial class MappableObject : ObservableObject
{
    public ushort Index { get; init; }
    public byte SubIndex { get; init; }
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";
    public string MappingType { get; init; } = "";
    public byte BitLength { get; init; }
    public string Address => $"0x{Index:X4}:{SubIndex:X2}";
}

public partial class PdoMapping : ObservableObject
{
    public ushort Index { get; init; }
    public byte SubIndex { get; init; }
    public byte BitLength { get; init; }
    public string Name { get; init; } = "";
    public string Display => $"{Name} (0x{Index:X4}:{SubIndex:X2}, {BitLength}bit)";
}

public partial class PdoChannelViewModel : ObservableObject
{
    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _isSyncMode = true;
    [ObservableProperty] private byte _syncFrames = 1;
    [ObservableProperty] private ushort _asyncIntervalMs = 100;
    [ObservableProperty] private uint _cobId;
    [ObservableProperty] private string _cobIdInput = "";
    public ObservableCollection<PdoMapping> Mappings { get; } = [];
    public string ChannelName { get; init; } = "";
    public byte ChannelNumber { get; init; }
    public bool IsTpdo { get; init; }
    public string CobIdDisplay => $"0x{CobId:X5}";

    partial void OnCobIdChanged(uint value)
    {
        CobIdInput = $"0x{value:X5}";
        OnPropertyChanged(nameof(CobIdDisplay));
    }

    public bool TryApplyCobIdInput(out string error)
    {
        if (TryParseCobId(CobIdInput, out var parsed))
        {
            CobId = parsed;
            error = "";
            return true;
        }

        error = $"{ChannelName} COB-ID 无效: {CobIdInput}";
        return false;
    }

    private static bool TryParseCobId(string? text, out uint cobId)
    {
        cobId = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        text = text.Trim();
        NumberStyles style = NumberStyles.Integer;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
            style = NumberStyles.AllowHexSpecifier;
        }

        return uint.TryParse(text, style, CultureInfo.InvariantCulture, out cobId)
               && cobId <= 0x7FFFFFFF;
    }
}

public partial class PdoConfigViewModel : ObservableObject
{
    private const string UnknownObjectName = "未命名对象";
    private readonly ITpdoConfigurator _tpdoConfig;
    private readonly IRpdoConfigurator _rpdoConfig;
    private readonly ISdoClient _sdo;
    private readonly INmtService _nmt;
    private readonly IMotorControllerFactory _motorFactory;
    private readonly byte _nodeId;

    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private MappableObject? _selectedObject;

    public ObservableCollection<MappableObject> MappableObjects { get; } = [];
    public ICollectionView FilteredMappableObjects { get; }
    public ObservableCollection<PdoChannelViewModel> TpdoChannels { get; } = [];
    public ObservableCollection<PdoChannelViewModel> RpdoChannels { get; } = [];

    public PdoConfigViewModel(
        ITpdoConfigurator tpdoConfig,
        IRpdoConfigurator rpdoConfig,
        ISdoClient sdo,
        INmtService nmt,
        IMotorControllerFactory motorFactory,
        byte nodeId,
        IReadOnlyList<ParameterDefinition>? edsDefinitions = null)
    {
        _tpdoConfig = tpdoConfig;
        _rpdoConfig = rpdoConfig;
        _sdo = sdo;
        _nmt = nmt;
        _motorFactory = motorFactory;
        _nodeId = nodeId;
        FilteredMappableObjects = CollectionViewSource.GetDefaultView(MappableObjects);
        FilteredMappableObjects.Filter = FilterMappableObject;

        for (byte i = 1; i <= 4; i++)
        {
            TpdoChannels.Add(new PdoChannelViewModel
            {
                ChannelName = $"TPDO{i}",
                ChannelNumber = i,
                IsTpdo = true,
                CobId = GetDefaultCobId(isTpdo: true, channelNumber: i, nodeId: _nodeId)
            });
            RpdoChannels.Add(new PdoChannelViewModel
            {
                ChannelName = $"RPDO{i}",
                ChannelNumber = i,
                IsTpdo = false,
                CobId = GetDefaultCobId(isTpdo: false, channelNumber: i, nodeId: _nodeId)
            });
        }

        if (edsDefinitions is { Count: > 0 })
        {
            var objects = BuildMappableObjectsFromEds(edsDefinitions);
            var defaultObjects = LoadMappableObjectsFromCsv(GetDefaultMappableObjectsPath());
            var merged = MergeMappableObjects(objects, defaultObjects);
            if (objects.Count > 0)
            {
                ReplaceMappableObjects(merged);
                int fallbackCount = merged.Count - objects.Count;
                StatusText = fallbackCount > 0
                    ? $"已从参数管理复用 EDS 对象 {objects.Count} 条，并补充默认对象 {fallbackCount} 条"
                    : $"已从参数管理复用 EDS 对象，共 {objects.Count} 条";
            }
            else
            {
                ReloadDefaultObjects();
            }
        }
        else
        {
            ReloadDefaultObjects();
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        FilteredMappableObjects.Refresh();
        if (SelectedObject is not null && !FilterMappableObject(SelectedObject))
            SelectedObject = null;
    }

    [RelayCommand]
    private void ReloadDefaultObjects()
    {
        var csvPath = GetDefaultMappableObjectsPath();
        var objects = LoadMappableObjectsFromCsv(csvPath);
        ReplaceMappableObjects(objects);
        StatusText = objects.Count > 0
            ? $"已加载默认对象列表，共 {objects.Count} 条"
            : "默认对象列表不存在或为空";
    }

    private void ReplaceMappableObjects(IReadOnlyList<MappableObject> objects)
    {
        MappableObjects.Clear();
        foreach (var obj in objects)
            MappableObjects.Add(obj);
    }

    private static IReadOnlyList<MappableObject> LoadMappableObjectsFromCsv(string csvPath)
    {
        if (!File.Exists(csvPath)) return [];

        var result = new List<MappableObject>();
        foreach (var line in File.ReadLines(csvPath).Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length < 6) continue;

            var indexStr = parts[0].Trim();
            if (!ushort.TryParse(indexStr.StartsWith("0x") ? indexStr[2..] : indexStr,
                System.Globalization.NumberStyles.HexNumber, null, out var index)) continue;

            if (!byte.TryParse(parts[1].Trim(), out var subIndex)) continue;
            if (!byte.TryParse(parts[5].Trim(), out var bitLen)) continue;

            result.Add(new MappableObject
            {
                Index = index,
                SubIndex = subIndex,
                Name = parts[2].Trim(),
                DataType = parts[3].Trim(),
                MappingType = parts[4].Trim(),
                BitLength = bitLen
            });
        }

        return result
            .OrderBy(o => o.Index)
            .ThenBy(o => o.SubIndex)
            .ToList();
    }

    private static IReadOnlyList<MappableObject> MergeMappableObjects(
        IReadOnlyList<MappableObject> primary,
        IReadOnlyList<MappableObject> fallback)
    {
        var map = new Dictionary<(ushort Index, byte SubIndex), MappableObject>();

        foreach (var obj in primary)
            map[(obj.Index, obj.SubIndex)] = obj;

        foreach (var obj in fallback)
        {
            var key = (obj.Index, obj.SubIndex);
            if (!map.ContainsKey(key))
                map[key] = obj;
        }

        return map.Values
            .OrderBy(o => o.Index)
            .ThenBy(o => o.SubIndex)
            .ToList();
    }

    private static string GetDefaultMappableObjectsPath()
        => Path.Combine(AppContext.BaseDirectory, "data", "pdo_mappable_objects.csv");

    private static IReadOnlyList<MappableObject> BuildMappableObjectsFromEds(IReadOnlyList<ParameterDefinition> definitions)
    {
        return definitions
            .GroupBy(d => (d.Index, d.SubIndex))
            .Select(g => g.First())
            .Select(def => new MappableObject
            {
                Index = def.Index,
                SubIndex = def.SubIndex,
                Name = def.Name,
                DataType = FormatDataType(def.DataType),
                MappingType = GetMappingType(def.Access),
                BitLength = (byte)(def.ByteLength * 8)
            })
            .OrderBy(o => o.Index)
            .ThenBy(o => o.SubIndex)
            .ToList();
    }

    private bool FilterMappableObject(object obj)
    {
        if (obj is not MappableObject item)
            return false;

        var keyword = SearchText?.Trim();
        if (string.IsNullOrWhiteSpace(keyword))
            return true;

        var normalized = keyword.Replace(" ", "", StringComparison.Ordinal);
        return item.Address.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || item.Address.Replace(" ", "", StringComparison.Ordinal).Contains(normalized, StringComparison.OrdinalIgnoreCase)
               || item.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || item.DataType.Contains(keyword, StringComparison.OrdinalIgnoreCase)
               || item.MappingType.Contains(keyword, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatDataType(ParameterDataType dataType) => dataType switch
    {
        ParameterDataType.Int8 => "S8",
        ParameterDataType.UInt8 => "U8",
        ParameterDataType.Int16 => "S16",
        ParameterDataType.UInt16 => "U16",
        ParameterDataType.Int32 => "S32",
        ParameterDataType.UInt32 => "U32",
        _ => dataType.ToString()
    };

    private static string GetMappingType(ParameterAccess access) => access switch
    {
        ParameterAccess.ReadOnly => "TPDO",
        ParameterAccess.WriteOnly => "RPDO",
        _ => "TPDO/RPDO"
    };

    [RelayCommand]
    private void AddMappingToChannel(PdoChannelViewModel? channel)
    {
        if (channel == null)
        {
            StatusText = "未找到目标通道";
            return;
        }

        if (SelectedObject == null)
        {
            StatusText = "请先在左侧列表选择一个映射对象";
            return;
        }

        if (channel.Mappings.Count >= 8)
        {
            StatusText = "每个PDO通道最多支持8个映射";
            return;
        }

        var totalBits = channel.Mappings.Sum(m => m.BitLength) + SelectedObject.BitLength;
        if (totalBits > 64)
        {
            StatusText = "PDO映射总长度不能超过64位";
            MessageBox.Show(
                $"{channel.ChannelName} 映射总长度超过8字节（64位），请调整映射后再试。",
                "PDO配置校验",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        channel.Mappings.Add(new PdoMapping
        {
            Index = SelectedObject.Index,
            SubIndex = SelectedObject.SubIndex,
            BitLength = SelectedObject.BitLength,
            Name = SelectedObject.Name
        });
        StatusText = $"已添加 {SelectedObject.Name} 到 {channel.ChannelName}";
    }

    [RelayCommand]
    private void RemoveMapping(PdoMapping? mapping)
    {
        if (mapping == null) return;

        var ownerChannel = TpdoChannels
            .Concat(RpdoChannels)
            .FirstOrDefault(ch => ch.Mappings.Contains(mapping));

        if (ownerChannel == null)
        {
            StatusText = "删除失败：未找到映射所属通道";
            return;
        }

        ownerChannel.Mappings.Remove(mapping);
        StatusText = $"已从 {ownerChannel.ChannelName} 移除 {mapping.Name}";
    }

    [RelayCommand]
    private async Task ApplyConfigAsync()
    {
        if (!ValidateEnabledChannelsCobId())
            return;

        if (!ValidateEnabledChannelsByteLength())
            return;

        StatusText = "正在切换到Pre-Operational状态...";
        _nmt.SendCommand(NmtCommand.EnterPreOperational, _nodeId);
        await Task.Delay(100);

        StatusText = "正在应用PDO配置...";
        int successCount = 0, failCount = 0;

        foreach (var ch in TpdoChannels.Where(c => c.IsEnabled))
        {
            ushort asyncInterval = ch.IsSyncMode ? (ushort)0 : ch.AsyncIntervalMs;
            var config = new TpdoConfig
            {
                CobId = ch.CobId,
                TransmissionType = ch.IsSyncMode ? ch.SyncFrames : (byte)0xFF,
                EventTimerMs = asyncInterval,
                InhibitTime = asyncInterval,
                Mappings = ch.Mappings.Select(m => (m.Index, m.SubIndex, m.BitLength)).ToList()
            };

            if (await _tpdoConfig.ConfigureAsync(_nodeId, ch.ChannelNumber, config))
                successCount++;
            else
            {
                failCount++;
                ch.Mappings.Clear();
                StatusText = $"{ch.ChannelName} 配置失败，已清空，请重新配置";
            }
        }

        foreach (var ch in RpdoChannels.Where(c => c.IsEnabled))
        {
            var config = new RpdoConfig
            {
                CobId = ch.CobId,
                TransmissionType = ch.IsSyncMode ? ch.SyncFrames : (byte)0xFF,
                Mappings = ch.Mappings.Select(m => (m.Index, m.SubIndex, m.BitLength)).ToList()
            };

            if (await _rpdoConfig.ConfigureAsync(_nodeId, ch.ChannelNumber, config))
                successCount++;
            else
            {
                failCount++;
                ch.Mappings.Clear();
                StatusText = $"{ch.ChannelName} 配置失败，已清空，请重新配置";
            }
        }

        StatusText = "正在切换到Operational状态...";
        _nmt.SendCommand(NmtCommand.StartRemoteNode, _nodeId);
        await Task.Delay(100);

        if (failCount == 0)
            StatusText = $"PDO配置完成，共 {successCount} 个通道";
        else
            StatusText = $"PDO配置完成，{successCount} 个成功，{failCount} 个失败";
    }

    private bool ValidateEnabledChannelsCobId()
    {
        foreach (var channel in TpdoChannels.Where(c => c.IsEnabled).Concat(RpdoChannels.Where(c => c.IsEnabled)))
        {
            if (channel.TryApplyCobIdInput(out var error))
                continue;

            StatusText = error;
            MessageBox.Show(
                $"{error}\n请输入十六进制(例如 0x180)或十进制，范围 0 ~ 0x7FFFFFFF。",
                "PDO配置校验",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private bool ValidateEnabledChannelsByteLength()
    {
        foreach (var channel in TpdoChannels.Where(c => c.IsEnabled).Concat(RpdoChannels.Where(c => c.IsEnabled)))
        {
            int totalBits = channel.Mappings.Sum(m => m.BitLength);
            if (totalBits <= 64) continue;

            StatusText = $"{channel.ChannelName} 映射总长度不能超过64位";
            MessageBox.Show(
                $"{channel.ChannelName} 当前映射长度为 {totalBits} 位，超过8字节（64位）限制，无法应用配置。",
                "PDO配置校验",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    [RelayCommand]
    private async Task ReadConfigAsync()
    {
        StatusText = "正在读取PDO配置...";
        await ReadTpdoConfigAsync();
        await ReadRpdoConfigAsync();
        StatusText = "PDO配置读取完成";
    }

    [RelayCommand]
    private async Task ClearPdoAsync()
    {
        StatusText = "正在清除 PDO 配置...";
        try
        {
            var motor = _motorFactory.Create(_nodeId);
            bool ok = await motor.ClearPdoConfigAsync();
            StatusText = ok ? "PDO 配置已清除" : "PDO 配置清除失败";
        }
        catch (Exception ex)
        {
            StatusText = $"PDO 配置清除出错: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveFlashAsync()
    {
        StatusText = "正在保存参数到 FLASH...";
        try
        {
            var data = BitConverter.GetBytes(0x65766173u);
            var r = await _sdo.WriteAsync(_nodeId, Cia402ObjectDictionary.Vendor.SaveParameters, data);
            StatusText = r.Success ? "FLASH 保存成功" : "FLASH 保存失败";
        }
        catch (Exception ex)
        {
            StatusText = $"FLASH 保存出错: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportConfig()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "JSON Files|*.json|All Files|*.*",
            Title = "导出 PDO 配置",
            FileName = $"pdo_config_node{_nodeId}_{DateTime.Now:yyyyMMdd_HHmmss}.json"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var dto = new PdoConfigDto
            {
                NodeId = _nodeId,
                TpdoChannels = TpdoChannels.Select(ToChannelDto).ToList(),
                RpdoChannels = RpdoChannels.Select(ToChannelDto).ToList()
            };

            var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dialog.FileName, json);
            StatusText = $"PDO 配置已导出: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ImportConfig()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "JSON Files|*.json|All Files|*.*",
            Title = "导入 PDO 配置"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var json = File.ReadAllText(dialog.FileName);
            var dto = JsonSerializer.Deserialize<PdoConfigDto>(json);
            if (dto is null)
            {
                StatusText = "导入失败: 文件内容为空或格式错误";
                return;
            }

            ApplyChannelDtos(TpdoChannels, dto.TpdoChannels);
            ApplyChannelDtos(RpdoChannels, dto.RpdoChannels);

            StatusText = $"PDO 配置已导入，节点 ID: {dto.NodeId}";
        }
        catch (Exception ex)
        {
            StatusText = $"导入失败: {ex.Message}";
        }
    }

    private static PdoChannelDto ToChannelDto(PdoChannelViewModel ch) => new()
    {
        ChannelNumber = ch.ChannelNumber,
        CobId = $"0x{ch.CobId:X5}",
        IsEnabled = ch.IsEnabled,
        IsSyncMode = ch.IsSyncMode,
        SyncFrames = ch.SyncFrames,
        AsyncIntervalMs = ch.AsyncIntervalMs,
        Mappings = ch.Mappings.Select(m => new PdoMappingDto
        {
            Index = $"0x{m.Index:X4}",
            SubIndex = $"0x{m.SubIndex:X2}",
            BitLength = m.BitLength,
            Name = m.Name
        }).ToList()
    };

    private void ApplyChannelDtos(ObservableCollection<PdoChannelViewModel> channels, List<PdoChannelDto>? dtos)
    {
        if (dtos is null) return;

        foreach (var dto in dtos)
        {
            var ch = channels.FirstOrDefault(c => c.ChannelNumber == dto.ChannelNumber);
            if (ch is null) continue;

            ch.IsEnabled = dto.IsEnabled;
            ch.IsSyncMode = dto.IsSyncMode;
            ch.SyncFrames = dto.SyncFrames;
            ch.AsyncIntervalMs = dto.AsyncIntervalMs;

            if (TryParseHex(dto.CobId, out var cobId))
                ch.CobId = cobId;

            ch.Mappings.Clear();
            if (dto.Mappings is null) continue;

            foreach (var m in dto.Mappings)
            {
                if (!TryParseHex(m.Index, out var index))
                    continue;
                if (!TryParseHex(m.SubIndex, out var sub))
                    continue;

                ch.Mappings.Add(new PdoMapping
                {
                    Index = (ushort)index,
                    SubIndex = (byte)sub,
                    BitLength = m.BitLength,
                    Name = m.Name
                });
            }
        }
    }

    private static bool TryParseHex(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private async Task ReadTpdoConfigAsync()
    {
        for (byte i = 1; i <= 4; i++)
        {
            var ch = TpdoChannels[i - 1];
            ushort commIdx = (ushort)(0x1800 + i - 1);
            ushort mapIdx = (ushort)(0x1A00 + i - 1);

            var cobResult = await _sdo.ReadAsync(_nodeId, new OdAddress(commIdx, 0x01));
            if (!cobResult.Success) continue;

            uint rawCobId = BitConverter.ToUInt32(cobResult.Data!, 0);
            ch.CobId = rawCobId & 0x7FFFFFFF;
            ch.IsEnabled = (rawCobId & 0x80000000) == 0;

            var typeResult = await _sdo.ReadAsync(_nodeId, new OdAddress(commIdx, 0x02));
            if (typeResult.Success)
            {
                byte transType = typeResult.Data![0];
                ch.IsSyncMode = transType <= 240;
                ch.SyncFrames = ch.IsSyncMode ? transType : (byte)1;
            }

            var timerResult = await _sdo.ReadAsync(_nodeId, new OdAddress(commIdx, 0x05));
            if (timerResult.Success)
                ch.AsyncIntervalMs = BitConverter.ToUInt16(timerResult.Data!, 0);

            var countResult = await _sdo.ReadAsync(_nodeId, new OdAddress(mapIdx, 0x00));
            if (!countResult.Success) continue;

            byte count = countResult.Data![0];
            ch.Mappings.Clear();
            for (byte j = 1; j <= count && j <= 8; j++)
            {
                var mapResult = await _sdo.ReadAsync(_nodeId, new OdAddress(mapIdx, j));
                if (!mapResult.Success) continue;

                uint mapValue = BitConverter.ToUInt32(mapResult.Data!, 0);
                ushort idx = (ushort)(mapValue >> 16);
                byte sub = (byte)((mapValue >> 8) & 0xFF);
                byte bits = (byte)(mapValue & 0xFF);

                var obj = MappableObjects.FirstOrDefault(o => o.Index == idx && o.SubIndex == sub);
                ch.Mappings.Add(new PdoMapping
                {
                    Index = idx,
                    SubIndex = sub,
                    BitLength = bits,
                    Name = obj?.Name ?? $"{UnknownObjectName} 0x{idx:X4}:{sub:X2}"
                });
            }
        }
    }

    private async Task ReadRpdoConfigAsync()
    {
        for (byte i = 1; i <= 4; i++)
        {
            var ch = RpdoChannels[i - 1];
            ushort commIdx = (ushort)(0x1400 + i - 1);
            ushort mapIdx = (ushort)(0x1600 + i - 1);

            var cobResult = await _sdo.ReadAsync(_nodeId, new OdAddress(commIdx, 0x01));
            if (!cobResult.Success) continue;

            uint rawCobId = BitConverter.ToUInt32(cobResult.Data!, 0);
            ch.CobId = rawCobId & 0x7FFFFFFF;
            ch.IsEnabled = (rawCobId & 0x80000000) == 0;

            var typeResult = await _sdo.ReadAsync(_nodeId, new OdAddress(commIdx, 0x02));
            if (typeResult.Success)
            {
                byte transType = typeResult.Data![0];
                ch.IsSyncMode = transType <= 240;
                ch.SyncFrames = ch.IsSyncMode ? transType : (byte)1;
            }

            var countResult = await _sdo.ReadAsync(_nodeId, new OdAddress(mapIdx, 0x00));
            if (!countResult.Success) continue;

            byte count = countResult.Data![0];
            ch.Mappings.Clear();
            for (byte j = 1; j <= count && j <= 8; j++)
            {
                var mapResult = await _sdo.ReadAsync(_nodeId, new OdAddress(mapIdx, j));
                if (!mapResult.Success) continue;

                uint mapValue = BitConverter.ToUInt32(mapResult.Data!, 0);
                ushort idx = (ushort)(mapValue >> 16);
                byte sub = (byte)((mapValue >> 8) & 0xFF);
                byte bits = (byte)(mapValue & 0xFF);

                var obj = MappableObjects.FirstOrDefault(o => o.Index == idx && o.SubIndex == sub);
                ch.Mappings.Add(new PdoMapping
                {
                    Index = idx,
                    SubIndex = sub,
                    BitLength = bits,
                    Name = obj?.Name ?? $"{UnknownObjectName} 0x{idx:X4}:{sub:X2}"
                });
            }
        }
    }

    private static uint GetDefaultCobId(bool isTpdo, byte channelNumber, byte nodeId)
    {
        uint baseId = isTpdo
            ? (uint)(0x180 + ((channelNumber - 1) * 0x100))
            : (uint)(0x200 + ((channelNumber - 1) * 0x100));

        return baseId + nodeId;
    }
}

public class PdoConfigDto
{
    public byte NodeId { get; set; }
    public List<PdoChannelDto> TpdoChannels { get; set; } = [];
    public List<PdoChannelDto> RpdoChannels { get; set; } = [];
}

public class PdoChannelDto
{
    public byte ChannelNumber { get; set; }
    public string CobId { get; set; } = "";
    public bool IsEnabled { get; set; }
    public bool IsSyncMode { get; set; } = true;
    public byte SyncFrames { get; set; } = 1;
    public ushort AsyncIntervalMs { get; set; } = 100;
    public List<PdoMappingDto> Mappings { get; set; } = [];
}

public class PdoMappingDto
{
    public string Index { get; set; } = "";
    public string SubIndex { get; set; } = "";
    public byte BitLength { get; set; }
    public string Name { get; set; } = "";
}
