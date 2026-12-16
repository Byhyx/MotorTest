using System.Collections.ObjectModel;
using MotorTester.Core.Abstractions;

namespace MotorTester.Core.Trend;

/// <summary>
/// 一次采集记录（仅会话内存，冻结后只读）。
/// 固定捕获全部 9 个 TrendChannel 通道，由 TrendRecordCapture.Complete 生成。
/// </summary>
public sealed class TrendRecord
{
    private readonly IReadOnlyDictionary<TrendChannel, IReadOnlyList<TrendPoint>> _channels;

    /// <summary>记录名称</summary>
    public string Name { get; }

    /// <summary>第一条采样时间（无采样时为捕获创建时间）</summary>
    public DateTime StartTime { get; }

    /// <summary>最后一条采样时间（无采样时为捕获创建时间）</summary>
    public DateTime EndTime { get; }

    /// <summary>记录时长 = EndTime - StartTime</summary>
    public TimeSpan Duration => EndTime - StartTime;

    /// <summary>是否为自动记录（false = 手动记录）</summary>
    public bool IsAuto { get; }

    /// <summary>是否因容量上限被截断（达到每通道点数上限后停止追加）</summary>
    public bool Truncated { get; }

    /// <summary>采样点数（全部通道一致）</summary>
    public int SampleCount { get; }

    /// <summary>附加元数据（如节点号、工况备注），冻结只读</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; }

    /// <summary>记录开始时的参数快照，冻结只读</summary>
    public IReadOnlyDictionary<string, string> ParameterSnapshot { get; }

    internal TrendRecord(
        string name,
        DateTime startTime,
        DateTime endTime,
        bool isAuto,
        bool truncated,
        int sampleCount,
        IReadOnlyDictionary<string, string> metadata,
        IReadOnlyDictionary<string, string> parameterSnapshot,
        IReadOnlyDictionary<TrendChannel, TrendPoint[]> channels)
    {
        Name = name;
        StartTime = startTime;
        EndTime = endTime;
        IsAuto = isAuto;
        Truncated = truncated;
        SampleCount = sampleCount;
        Metadata = metadata;
        ParameterSnapshot = parameterSnapshot;

        var frozen = new Dictionary<TrendChannel, IReadOnlyList<TrendPoint>>(channels.Count);
        foreach (var (channel, points) in channels)
            frozen[channel] = Array.AsReadOnly(points);
        _channels = frozen;
    }

    /// <summary>获取指定通道的冻结采样点（按时间升序）</summary>
    public IReadOnlyList<TrendPoint> GetChannel(TrendChannel channel) =>
        _channels.TryGetValue(channel, out var points) ? points : Array.Empty<TrendPoint>();
}

/// <summary>
/// 采集记录捕获器（线程安全，lock 保护）。
/// 采集期间逐帧追加全部 9 个 TrendChannel 通道数据，每通道容量上限 200,000 点；
/// 达到上限后停止追加并置 Truncated=true，CapacityReached 事件只触发一次。
/// 调用 Complete 冻结为 TrendRecord，之后 Append 直接忽略。
/// </summary>
public sealed class TrendRecordCapture
{
    internal const int DefaultCapacity = 200_000;
    private static readonly TrendChannel[] OrderedChannels = Enum.GetValues<TrendChannel>();

    private readonly Lock _lock = new();
    private readonly List<TrendPoint>[] _channelData;
    private readonly int _capacity;
    private readonly DateTime _createdAt = DateTime.UtcNow;

    private DateTime? _firstSampleTime;
    private DateTime? _lastSampleTime;
    private int _sampleCount;
    private bool _truncated;
    private bool _capacityEventFired;
    private bool _completed;
    private TrendRecord? _record;

    /// <summary>达到容量上限时触发（仅一次，在锁外回调）</summary>
    public event Action? CapacityReached;

    public TrendRecordCapture() : this(DefaultCapacity)
    {
    }

    /// <summary>测试用：注入自定义每通道容量</summary>
    internal TrendRecordCapture(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须大于 0");
        _capacity = capacity;
        _channelData = new List<TrendPoint>[OrderedChannels.Length];
        for (int i = 0; i < _channelData.Length; i++)
            _channelData[i] = new List<TrendPoint>(Math.Min(capacity, 1024));
    }

    /// <summary>当前采样点数</summary>
    public int SampleCount
    {
        get { lock (_lock) return _sampleCount; }
    }

    /// <summary>第一条采样时间（尚无采样时为 null）；与 Complete 生成的 TrendRecord.StartTime 同源</summary>
    public DateTime? FirstSampleTime
    {
        get { lock (_lock) return _firstSampleTime; }
    }

    /// <summary>是否已达到容量上限而停止追加</summary>
    public bool Truncated
    {
        get { lock (_lock) return _truncated; }
    }

    /// <summary>是否已冻结为记录</summary>
    public bool IsCompleted
    {
        get { lock (_lock) return _completed; }
    }

    /// <summary>追加一帧采样（全部 9 通道），与显示缓冲共用同一采样时间</summary>
    public void Append(DateTime time, MotorRealtimeData data)
    {
        bool fireCapacity = false;

        lock (_lock)
        {
            if (_completed || _truncated)
                return;

            if (_sampleCount >= _capacity)
            {
                // 达到每通道容量上限：停止追加，仅首次触发容量事件
                _truncated = true;
                if (!_capacityEventFired)
                {
                    _capacityEventFired = true;
                    fireCapacity = true;
                }
            }
            else
            {
                _channelData[(int)TrendChannel.Speed].Add(new TrendPoint(time, data.ActualVelocity));
                _channelData[(int)TrendChannel.AbsPosition].Add(new TrendPoint(time, data.AbsolutePosition));
                _channelData[(int)TrendChannel.Torque].Add(new TrendPoint(time, data.ActualTorque));
                _channelData[(int)TrendChannel.Current].Add(new TrendPoint(time, data.ActualCurrent / 10.0));
                _channelData[(int)TrendChannel.Voltage].Add(new TrendPoint(time, data.BusVoltage));
                _channelData[(int)TrendChannel.CoilTemp].Add(new TrendPoint(time, data.CoilTemperature));
                _channelData[(int)TrendChannel.ModuleTemp].Add(new TrendPoint(time, data.ModuleTemperature));
                _channelData[(int)TrendChannel.Encoder2].Add(new TrendPoint(time, data.Encoder2Position));
                _channelData[(int)TrendChannel.UserPosition].Add(new TrendPoint(time, data.UserPosition));

                _sampleCount++;
                _firstSampleTime ??= time;
                _lastSampleTime = time;
            }
        }

        if (fireCapacity)
            CapacityReached?.Invoke();
    }

    /// <summary>
    /// 冻结为只读记录。重复调用返回首次冻结的实例。
    /// 元数据与参数快照会被复制，调用方后续修改不影响记录。
    /// </summary>
    public TrendRecord Complete(
        string name,
        bool isAuto,
        IReadOnlyDictionary<string, string> metadata,
        IReadOnlyDictionary<string, string> parameterSnapshot)
    {
        lock (_lock)
        {
            if (_record is not null)
                return _record;

            var channels = new Dictionary<TrendChannel, TrendPoint[]>(OrderedChannels.Length);
            foreach (TrendChannel ch in OrderedChannels)
                channels[ch] = _channelData[(int)ch].ToArray();

            DateTime startTime = _firstSampleTime ?? _createdAt;
            DateTime endTime = _lastSampleTime ?? _createdAt;

            _record = new TrendRecord(
                name,
                startTime,
                endTime,
                isAuto,
                _truncated,
                _sampleCount,
                new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(metadata)),
                new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(parameterSnapshot)),
                channels);
            _completed = true;
            return _record;
        }
    }
}
