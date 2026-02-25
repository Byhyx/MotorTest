namespace MotorTester.Core.Protocols;

/// <summary>报警码中文解码（37条，来自旧项目报警码定义）</summary>
public static class AlarmDecoder
{
    private static readonly Dictionary<uint, string> _map = new()
    {
        { 0x0003, "欠压" },
        { 0x0004, "过压" },
        { 0x0005, "电流采样异常" },
        { 0x0006, "过流" },
        { 0x0008, "速度超差报警" },
        { 0x0009, "位置超差报警" },
        { 0x0011, "编码器通信报警（初始化时）" },
        { 0x0012, "编码器通信报警（运行过程中）" },
        { 0x0013, "编码器内部错误" },
        { 0x0015, "第二编码器通信报警（初始化）" },
        { 0x0016, "第二编码器通信报警（运行中）" },
        { 0x0017, "驱动器过载报警" },
        { 0x0018, "电机过载报警" },
        { 0x0019, "NTC1 温度报警（线圈）" },
        { 0x0020, "NTC2 温度报警（模块）" },
        { 0x0021, "NTC2 设置的抱闸开启电压超出输入电压" },
        { 0x0030, "串行通讯故障" },
        { 0x0031, "串行通讯超时" },
        { 0x0300, "CANbus 硬件异常报警" },
        { 0x0302, "CANbus 监控心跳或节点保护错误" },
        { 0x0303, "CANbus Servo on 时收到 NMT Reset 命令" },
        { 0x0310, "CANopen 同步信号超时" },
        { 0x0311, "CANopen 同步信号太快" },
        { 0x0312, "CANopen 同步失效" },
        { 0x0313, "CANopen 数据初始错误" },
        { 0x0314, "CANbus 硬件异常警告/数据错误率高" },
        { 0x0315, "SDO 接收溢出" },
        { 0x0316, "PDO 接收溢出" },
        { 0x0317, "PDO 存取时 index 错误" },
        { 0x0318, "PDO 存取时 sub-index 错误" },
        { 0x0319, "PDO 存取时 size 错误" },
        { 0x0320, "PDO 物件只读不可写入" },
        { 0x0321, "PDO 存取时参数范围错误" },
        { 0x0322, "PDO 访问参数不支持" },
        { 0x0326, "必须将子索引清零时才可以访问" },
        { 0x0327, "PDO 访问其他错误" },
    };

    public static string Decode(uint code)
        => code == 0 ? "无" : _map.TryGetValue(code, out var desc) ? $"0x{code:X4} {desc}" : $"0x{code:X8}";
}
