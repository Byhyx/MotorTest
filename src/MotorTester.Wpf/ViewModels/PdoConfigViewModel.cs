using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MotorTester.Core.Abstractions;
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
    public ObservableCollection<PdoMapping> Mappings { get; } = [];
    public string ChannelName { get; init; } = "";
    public byte ChannelNumber { get; init; }
    public bool IsTpdo { get; init; }
    public string CobIdDisplay => $"0x{CobId:X5}";

    partial void OnCobIdChanged(uint value) => OnPropertyChanged(nameof(CobIdDisplay));
}

public partial class PdoConfigViewModel : ObservableObject
{
    private readonly ITpdoConfigurator _tpdoConfig;
    private readonly IRpdoConfigurator _rpdoConfig;
    private readonly ISdoClient _sdo;
    private readonly INmtService _nmt;
    private readonly byte _nodeId;

    [ObservableProperty] private string _statusText = "就绪";
    [ObservableProperty] private MappableObject? _selectedObject;
    [ObservableProperty] private PdoChannelViewModel? _selectedChannel;

    public ObservableCollection<MappableObject> MappableObjects { get; } = [];
    public ObservableCollection<PdoChannelViewModel> TpdoChannels { get; } = [];
    public ObservableCollection<PdoChannelViewModel> RpdoChannels { get; } = [];

    public PdoConfigViewModel(
        ITpdoConfigurator tpdoConfig,
        IRpdoConfigurator rpdoConfig,
        ISdoClient sdo,
        INmtService nmt,
        byte nodeId)
    {
        _tpdoConfig = tpdoConfig;
        _rpdoConfig = rpdoConfig;
        _sdo = sdo;
        _nmt = nmt;
        _nodeId = nodeId;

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

        LoadMappableObjects();
    }

    private void LoadMappableObjects()
    {
        var csvPath = Path.Combine(AppContext.BaseDirectory, "pdo_mappable_objects.csv");
        if (!File.Exists(csvPath)) return;

        foreach (var line in File.ReadLines(csvPath).Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length < 6) continue;

            var indexStr = parts[0].Trim();
            if (!ushort.TryParse(indexStr.StartsWith("0x") ? indexStr[2..] : indexStr,
                System.Globalization.NumberStyles.HexNumber, null, out var index)) continue;

            if (!byte.TryParse(parts[1].Trim(), out var subIndex)) continue;
            if (!byte.TryParse(parts[5].Trim(), out var bitLen)) continue;

            MappableObjects.Add(new MappableObject
            {
                Index = index,
                SubIndex = subIndex,
                Name = parts[2].Trim(),
                DataType = parts[3].Trim(),
                MappingType = parts[4].Trim(),
                BitLength = bitLen
            });
        }
    }

    [RelayCommand]
    private void SelectChannel(PdoChannelViewModel? channel)
    {
        SelectedChannel = channel;
        StatusText = channel != null ? $"已选择 {channel.ChannelName}" : "未选择通道";
    }

    [RelayCommand]
    private void AddMapping()
    {
        if (SelectedObject == null || SelectedChannel == null) return;
        if (SelectedChannel.Mappings.Count >= 8)
        {
            StatusText = "每个PDO通道最多支持8个映射";
            return;
        }

        var totalBits = SelectedChannel.Mappings.Sum(m => m.BitLength) + SelectedObject.BitLength;
        if (totalBits > 64)
        {
            StatusText = "PDO映射总长度不能超过64位";
            return;
        }

        SelectedChannel.Mappings.Add(new PdoMapping
        {
            Index = SelectedObject.Index,
            SubIndex = SelectedObject.SubIndex,
            BitLength = SelectedObject.BitLength,
            Name = SelectedObject.Name
        });
        StatusText = $"已添加 {SelectedObject.Name} 到 {SelectedChannel.ChannelName}";
    }

    [RelayCommand]
    private void RemoveMapping(PdoMapping? mapping)
    {
        if (mapping == null || SelectedChannel == null) return;
        SelectedChannel.Mappings.Remove(mapping);
        StatusText = $"已移除 {mapping.Name}";
    }

    [RelayCommand]
    private async Task ApplyConfigAsync()
    {
        StatusText = "正在切换到Pre-Operational状态...";
        _nmt.SendCommand(NmtCommand.EnterPreOperational, _nodeId);
        await Task.Delay(100);

        StatusText = "正在应用PDO配置...";
        int successCount = 0, failCount = 0;

        foreach (var ch in TpdoChannels.Where(c => c.IsEnabled))
        {
            var config = new TpdoConfig
            {
                TransmissionType = ch.IsSyncMode ? ch.SyncFrames : (byte)0xFF,
                EventTimerMs = ch.IsSyncMode ? (ushort)0 : ch.AsyncIntervalMs,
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

    [RelayCommand]
    private async Task ReadConfigAsync()
    {
        StatusText = "正在读取PDO配置...";
        await ReadTpdoConfigAsync();
        await ReadRpdoConfigAsync();
        StatusText = "PDO配置读取完成";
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
                    Name = obj?.Name ?? "未知对象"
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
                    Name = obj?.Name ?? "未知对象"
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
