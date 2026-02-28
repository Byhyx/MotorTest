namespace MotorTester.Core.Trend;

/// <summary>趋势图可选通道（9条）</summary>
public enum TrendChannel
{
    Speed,          // 速度 rpm
    AbsPosition,    // 绝对位置 counts
    Torque,         // 转矩 raw
    Current,        // 电流 ×0.1A
    Voltage,        // 母线电压 raw
    CoilTemp,       // 线圈温度 °C
    ModuleTemp,     // 模块温度 °C
    Encoder2,       // 第二编码器 counts
    UserPosition,   // 用户位置 counts
}

public static class TrendChannelMeta
{
    public record ChannelInfo(string DisplayName, string Unit, bool DefaultVisible, bool RightAxis);

    public static readonly IReadOnlyDictionary<TrendChannel, ChannelInfo> All =
        new Dictionary<TrendChannel, ChannelInfo>
        {
            [TrendChannel.Speed]        = new("速度",       "rpm",    false, true),
            [TrendChannel.AbsPosition]  = new("绝对位置",   "counts", false, true),
            [TrendChannel.Torque]       = new("转矩",       "raw",    false, true),
            [TrendChannel.Current]      = new("电流",       "A",      false, false),
            [TrendChannel.Voltage]      = new("母线电压",   "raw",    false, false),
            [TrendChannel.CoilTemp]     = new("线圈温度",   "°C",     false, false),
            [TrendChannel.ModuleTemp]   = new("模块温度",   "°C",     false, false),
            [TrendChannel.Encoder2]     = new("第二编码器", "counts", false, true),
            [TrendChannel.UserPosition] = new("用户位置",   "counts", false, true),
        };
}
