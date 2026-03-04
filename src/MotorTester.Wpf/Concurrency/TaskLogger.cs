namespace MotorTester.Wpf.Concurrency;

/// <summary>统一任务日志格式：NodeId + 来源页 + TaskKind + 结果</summary>
public static class TaskLogger
{
    public static string FormatAcquireSuccess(byte nodeId, string owner, NodeTaskKind kind)
        => $"[节点 0x{nodeId:X2}] {owner} ({kind}) - 已获取";

    public static string FormatAcquireFailed(byte nodeId, string owner, NodeTaskKind kind, string? busyOwner)
        => string.IsNullOrWhiteSpace(busyOwner)
            ? $"[节点 0x{nodeId:X2}] {owner} ({kind}) - 失败: 任务忙"
            : $"[节点 0x{nodeId:X2}] {owner} ({kind}) - 失败: 占用中 ({busyOwner})";

    public static string FormatTaskComplete(byte nodeId, string owner, NodeTaskKind kind, bool success, string? error = null)
        => success
            ? $"[节点 0x{nodeId:X2}] {owner} ({kind}) - 完成"
            : $"[节点 0x{nodeId:X2}] {owner} ({kind}) - 失败: {error ?? "未知错误"}";

    public static string FormatMasterStop(byte nodeId)
        => $"[主控停止] 节点 0x{nodeId:X2} 所有任务已停止";

    public static string FormatGlobalStop()
        => "[全局急停] 所有节点任务已停止";
}
