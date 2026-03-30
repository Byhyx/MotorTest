using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Wpf.ViewModels;

public partial class BatchSendItem : ObservableObject
{
    [ObservableProperty] private int _order;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private uint _frameId;
    [ObservableProperty] private byte[] _data = [];
    [ObservableProperty] private int _framesPerSend = 1;
    [ObservableProperty] private bool _incrementFrameId;
    [ObservableProperty] private bool _incrementData;
    [ObservableProperty] private int _sendTimes = 1;
    [ObservableProperty] private int _intervalMs;

    public int Dlc => Data.Length;
    public string FrameIdHex => $"0x{FrameId:X3}";
    public string DataHex => string.Join(" ", Data.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    partial void OnFrameIdChanged(uint value) => OnPropertyChanged(nameof(FrameIdHex));

    partial void OnDataChanged(byte[] value)
    {
        OnPropertyChanged(nameof(Dlc));
        OnPropertyChanged(nameof(DataHex));
    }

    public BatchSendItem Clone()
    {
        return new BatchSendItem
        {
            Order = Order,
            Name = Name,
            FrameId = FrameId,
            Data = Data.ToArray(),
            FramesPerSend = FramesPerSend,
            IncrementFrameId = IncrementFrameId,
            IncrementData = IncrementData,
            SendTimes = SendTimes,
            IntervalMs = IntervalMs
        };
    }
}

public partial class BatchSendViewModel : ObservableObject, IDisposable
{
    private const uint MaxStandardFrameId = 0x7FF;
    private const int MaxCanDlc = 8;
    private const int MaxListItems = 5000;

    private readonly ICanBus _canBus;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private CancellationTokenSource? _sendCts;
    private bool _disposed;

    [ObservableProperty] private string _frameIdInput = "601";
    [ObservableProperty] private string _dataInput = "40 60 60 00 00 00 00 00";
    [ObservableProperty] private int _dlc = 8;
    [ObservableProperty] private bool _incrementFrameId;
    [ObservableProperty] private bool _incrementData;
    [ObservableProperty] private string _framesPerSendInput = "1";
    [ObservableProperty] private string _sendTimesInput = "1";
    [ObservableProperty] private string _intervalMsInput = "0";
    [ObservableProperty] private string _nameInput = string.Empty;

    [ObservableProperty] private BatchSendItem? _selectedListItem;
    [ObservableProperty] private string _listSendCyclesInput = "1";
    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private string _statusText = "Ready";

    public ObservableCollection<BatchSendItem> ListItems { get; } = [];

    public BatchSendViewModel(ICanBus canBus)
    {
        _canBus = canBus;
        UpdateDlc();
    }

    partial void OnDataInputChanged(string value) => UpdateDlc();

    partial void OnSelectedListItemChanged(BatchSendItem? value)
    {
        if (value is null) return;

        FrameIdInput = value.FrameId.ToString("X3", CultureInfo.InvariantCulture);
        DataInput = value.DataHex;
        Dlc = value.Dlc;
        IncrementFrameId = value.IncrementFrameId;
        IncrementData = value.IncrementData;
        FramesPerSendInput = value.FramesPerSend.ToString(CultureInfo.InvariantCulture);
        SendTimesInput = value.SendTimes.ToString(CultureInfo.InvariantCulture);
        IntervalMsInput = value.IntervalMs.ToString(CultureInfo.InvariantCulture);
        NameInput = value.Name;
    }

    [RelayCommand]
    private void AddToList()
    {
        if (ListItems.Count >= MaxListItems)
        {
            StatusText = $"List item count cannot exceed {MaxListItems}";
            return;
        }

        if (!TryBuildEditorItem(out var item, out var error))
        {
            StatusText = error;
            return;
        }

        item.Order = ListItems.Count + 1;
        ListItems.Add(item);
        SelectedListItem = item;
        StatusText = $"Added item #{item.Order}";
    }

    [RelayCommand]
    private void UpdateSelected()
    {
        if (SelectedListItem is null)
        {
            StatusText = "Select a list item first";
            return;
        }

        if (!TryBuildEditorItem(out var item, out var error))
        {
            StatusText = error;
            return;
        }

        SelectedListItem.Name = item.Name;
        SelectedListItem.FrameId = item.FrameId;
        SelectedListItem.Data = item.Data;
        SelectedListItem.FramesPerSend = item.FramesPerSend;
        SelectedListItem.IncrementFrameId = item.IncrementFrameId;
        SelectedListItem.IncrementData = item.IncrementData;
        SelectedListItem.SendTimes = item.SendTimes;
        SelectedListItem.IntervalMs = item.IntervalMs;
        StatusText = $"Updated item #{SelectedListItem.Order}";
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (SelectedListItem is null)
        {
            StatusText = "Select a list item first";
            return;
        }

        int removedOrder = SelectedListItem.Order;
        ListItems.Remove(SelectedListItem);
        SelectedListItem = null;
        RefreshOrders();
        StatusText = $"Deleted item #{removedOrder}";
    }

    [RelayCommand]
    private void MoveUp()
    {
        if (SelectedListItem is null)
        {
            StatusText = "Select a list item first";
            return;
        }

        int index = ListItems.IndexOf(SelectedListItem);
        if (index <= 0)
        {
            StatusText = "Already at top";
            return;
        }

        ListItems.Move(index, index - 1);
        RefreshOrders();
        StatusText = "Moved up";
    }

    [RelayCommand]
    private void MoveDown()
    {
        if (SelectedListItem is null)
        {
            StatusText = "Select a list item first";
            return;
        }

        int index = ListItems.IndexOf(SelectedListItem);
        if (index < 0 || index >= ListItems.Count - 1)
        {
            StatusText = "Already at bottom";
            return;
        }

        ListItems.Move(index, index + 1);
        RefreshOrders();
        StatusText = "Moved down";
    }

    [RelayCommand]
    private async Task SendNowAsync()
    {
        if (!TryBuildEditorItem(out var item, out var error))
        {
            StatusText = error;
            return;
        }

        await RunSendAsync(
            async token =>
            {
                await ExecuteItemAsync(item, hasNextInstruction: false, token);
                StatusText = "Send now complete";
            },
            "Sending...");
    }

    [RelayCommand]
    private async Task SendListAsync()
    {
        if (ListItems.Count == 0)
        {
            StatusText = "List is empty";
            return;
        }

        if (!TryParsePositiveInt(ListSendCyclesInput, out int cycles))
        {
            StatusText = "Loop count must be a positive integer";
            return;
        }

        var snapshot = ListItems.Select(item => item.Clone()).ToList();

        await RunSendAsync(
            async token =>
            {
                for (int cycle = 0; cycle < cycles; cycle++)
                {
                    for (int index = 0; index < snapshot.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        StatusText = $"Running {cycle + 1}/{cycles}, item {index + 1}/{snapshot.Count}";
                        var current = snapshot[index];
                        bool hasNextInstruction = cycle < cycles - 1 || index < snapshot.Count - 1;
                        await ExecuteItemAsync(current, hasNextInstruction, token);
                    }
                }

                StatusText = "List send complete";
            },
            "Sending list...");
    }

    [RelayCommand]
    private void CancelSend()
    {
        if (_sendCts is null)
        {
            StatusText = "No active send task";
            return;
        }

        _sendCts.Cancel();
        StatusText = "Cancel requested";
    }

    [RelayCommand]
    private void SaveToFile()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "XML Files|*.xml|All Files|*.*",
            Title = "Save send list",
            FileName = $"batch_send_{DateTime.Now:yyyyMMdd_HHmmss}.xml"
        };
        if (dialog.ShowDialog() != true) return;

        if (!TryParsePositiveInt(ListSendCyclesInput, out int cycles))
        {
            StatusText = "Loop count must be a positive integer";
            return;
        }

        var profile = new BatchSendProfile
        {
            ListSendCycles = cycles,
            Items = ListItems.Select(ToDto).ToList()
        };

        try
        {
            var serializer = new XmlSerializer(typeof(BatchSendProfile));
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true
            };

            using var stream = File.Create(dialog.FileName);
            using var writer = XmlWriter.Create(stream, settings);
            serializer.Serialize(writer, profile);

            StatusText = $"Saved: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            StatusText = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void LoadFromFile()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "XML Files|*.xml|All Files|*.*",
            Title = "Load send list"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var serializer = new XmlSerializer(typeof(BatchSendProfile));
            using var stream = File.OpenRead(dialog.FileName);
            if (serializer.Deserialize(stream) is not BatchSendProfile profile)
            {
                StatusText = "Invalid XML content";
                return;
            }

            if (profile.Items.Count > MaxListItems)
            {
                StatusText = $"Load failed: item count exceeds {MaxListItems}";
                return;
            }

            ListItems.Clear();
            int order = 1;
            foreach (var dto in profile.Items)
            {
                if (!TryParseFrameId(dto.FrameId, out uint frameId))
                    throw new InvalidDataException($"Item {order}: invalid FrameId");
                if (!TryParseData(dto.Data, out byte[] data, out string dataError))
                    throw new InvalidDataException($"Item {order}: {dataError}");
                if (!IsValidPositive(dto.FramesPerSend))
                    throw new InvalidDataException($"Item {order}: FramesPerSend must be > 0");
                if (!IsValidPositive(dto.SendTimes))
                    throw new InvalidDataException($"Item {order}: SendTimes must be > 0");
                if (dto.IntervalMs < 0)
                    throw new InvalidDataException($"Item {order}: IntervalMs must be >= 0");

                ListItems.Add(new BatchSendItem
                {
                    Order = order++,
                    Name = dto.Name,
                    FrameId = frameId,
                    Data = data,
                    FramesPerSend = dto.FramesPerSend,
                    IncrementFrameId = dto.IncrementFrameId,
                    IncrementData = dto.IncrementData,
                    SendTimes = dto.SendTimes,
                    IntervalMs = dto.IntervalMs
                });
            }

            ListSendCyclesInput = IsValidPositive(profile.ListSendCycles)
                ? profile.ListSendCycles.ToString(CultureInfo.InvariantCulture)
                : "1";
            SelectedListItem = null;
            StatusText = $"Loaded {ListItems.Count} items";
        }
        catch (Exception ex)
        {
            StatusText = $"Load failed: {ex.Message}";
        }
    }

    private async Task RunSendAsync(Func<CancellationToken, Task> action, string startMessage)
    {
        if (!await _sendLock.WaitAsync(0))
        {
            StatusText = "Another send task is already running";
            return;
        }

        _sendCts = new CancellationTokenSource();
        IsSending = true;
        StatusText = startMessage;

        try
        {
            await action(_sendCts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Canceled";
        }
        catch (Exception ex)
        {
            StatusText = $"Send failed: {ex.Message}";
        }
        finally
        {
            _sendCts.Dispose();
            _sendCts = null;
            IsSending = false;
            _sendLock.Release();
        }
    }

    private async Task ExecuteItemAsync(BatchSendItem item, bool hasNextInstruction, CancellationToken token)
    {
        uint currentFrameId = item.FrameId;
        byte[] currentData = item.Data.ToArray();
        int totalFrames = item.SendTimes * item.FramesPerSend;
        int sentFrames = 0;

        for (int repeat = 0; repeat < item.SendTimes; repeat++)
        {
            for (int frameIndex = 0; frameIndex < item.FramesPerSend; frameIndex++)
            {
                token.ThrowIfCancellationRequested();
                _canBus.Send(new CanFrame(currentFrameId, currentData.ToArray()));
                sentFrames++;

                if (item.IncrementFrameId)
                    currentFrameId = (currentFrameId + 1) & MaxStandardFrameId;
                if (item.IncrementData)
                    IncrementLittleEndian(currentData);

                bool hasNextFrameInItem = sentFrames < totalFrames;
                if (item.IntervalMs > 0 && (hasNextFrameInItem || hasNextInstruction))
                    await Task.Delay(item.IntervalMs, token);
            }
        }
    }

    private bool TryBuildEditorItem(out BatchSendItem item, out string error)
    {
        item = new BatchSendItem();
        error = string.Empty;

        if (!TryParseFrameId(FrameIdInput, out uint frameId))
        {
            error = "FrameId must be in 0x000~0x7FF";
            return false;
        }

        if (!TryParseData(DataInput, out byte[] data, out string dataError))
        {
            error = dataError;
            return false;
        }

        if (!TryParsePositiveInt(FramesPerSendInput, out int framesPerSend))
        {
            error = "Frames per send must be a positive integer";
            return false;
        }

        if (!TryParsePositiveInt(SendTimesInput, out int sendTimes))
        {
            error = "Send times must be a positive integer";
            return false;
        }

        if (!TryParseNonNegativeInt(IntervalMsInput, out int intervalMs))
        {
            error = "Interval must be a non-negative integer";
            return false;
        }

        string name = NameInput.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = $"Item{ListItems.Count + 1}";

        item.Name = name;
        item.FrameId = frameId;
        item.Data = data;
        item.FramesPerSend = framesPerSend;
        item.IncrementFrameId = IncrementFrameId;
        item.IncrementData = IncrementData;
        item.SendTimes = sendTimes;
        item.IntervalMs = intervalMs;
        return true;
    }

    private void UpdateDlc()
    {
        if (TryParseData(DataInput, out byte[] data, out _))
            Dlc = data.Length;
        else
            Dlc = 0;
    }

    private void RefreshOrders()
    {
        for (int i = 0; i < ListItems.Count; i++)
            ListItems[i].Order = i + 1;
    }

    private static bool TryParseFrameId(string input, out uint frameId)
    {
        frameId = 0;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        string raw = input.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            raw = raw[2..];

        bool parsed = uint.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out frameId)
                   || uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out frameId);
        return parsed && frameId <= MaxStandardFrameId;
    }

    private static bool TryParseData(string input, out byte[] data, out string error)
    {
        data = [];
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
            return true;

        var parts = input.Replace(",", " ", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length > MaxCanDlc)
        {
            error = $"Data length cannot exceed {MaxCanDlc} bytes";
            return false;
        }

        var bytes = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i];
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                token = token[2..];

            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
            {
                error = $"Invalid byte at position {i + 1}: {parts[i]}";
                return false;
            }
        }

        data = bytes;
        return true;
    }

    private static bool TryParsePositiveInt(string input, out int value)
    {
        return int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && IsValidPositive(value);
    }

    private static bool TryParseNonNegativeInt(string input, out int value)
    {
        return int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= 0;
    }

    private static bool IsValidPositive(int value) => value > 0;

    private static void IncrementLittleEndian(byte[] data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            data[i]++;
            if (data[i] != 0)
                break;
        }
    }

    private static BatchSendItemDto ToDto(BatchSendItem item)
    {
        return new BatchSendItemDto
        {
            Name = item.Name,
            FrameId = item.FrameId.ToString("X3", CultureInfo.InvariantCulture),
            Data = item.DataHex,
            FramesPerSend = item.FramesPerSend,
            IncrementFrameId = item.IncrementFrameId,
            IncrementData = item.IncrementData,
            SendTimes = item.SendTimes,
            IntervalMs = item.IntervalMs
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _sendCts?.Cancel();
        _sendCts?.Dispose();
        _sendCts = null;
    }

    [XmlRoot("BatchSendProfile")]
    public class BatchSendProfile
    {
        public int ListSendCycles { get; set; } = 1;

        [XmlArray("Items")]
        [XmlArrayItem("Item")]
        public List<BatchSendItemDto> Items { get; set; } = [];
    }

    public class BatchSendItemDto
    {
        [XmlAttribute("name")]
        public string Name { get; set; } = string.Empty;

        [XmlAttribute("frameId")]
        public string FrameId { get; set; } = "000";

        [XmlAttribute("data")]
        public string Data { get; set; } = string.Empty;

        [XmlAttribute("framesPerSend")]
        public int FramesPerSend { get; set; } = 1;

        [XmlAttribute("incrementFrameId")]
        public bool IncrementFrameId { get; set; }

        [XmlAttribute("incrementData")]
        public bool IncrementData { get; set; }

        [XmlAttribute("sendTimes")]
        public int SendTimes { get; set; } = 1;

        [XmlAttribute("intervalMs")]
        public int IntervalMs { get; set; }
    }
}
