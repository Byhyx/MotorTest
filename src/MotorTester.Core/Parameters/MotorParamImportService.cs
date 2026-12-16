using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Parameters;

/// <summary>电机方向：正向(同向)=0，反向=1。</summary>
public enum MotorDirection
{
    Forward = 0,
    Reverse = 1
}

/// <summary>单轴操作结果。</summary>
public readonly record struct MotorParamOperationResult(
    byte NodeId, bool Success, string Message, int Written = 0, int Total = 0);

/// <summary>单轴导入进度。</summary>
public readonly record struct MotorParamProgress(
    byte NodeId, int Percent, string Message, int Written, int Total);

/// <summary>
/// F503 电机参数配置服务：
/// - 方向清除：0x2001:00 = 0/1，再写 0x1011:01/0x1011:04 = "load"；
/// - CSV 导入：按对象字典数据类型写参数，最后写 0x1010:01 = "save"。
/// </summary>
public sealed class MotorParamImportService
{
    public const ushort IndexMotorDirection = 0x2001;
    public const ushort IndexRestoreParameters = 0x1011;
    public const ushort IndexStoreParameters = 0x1010;
    public const ushort IndexSlaveStationId = 0x2026;
    public const ushort IndexCommBaudRate = 0x2027;

    private const int DirectionDelayMs = 30;

    // ASCII "load" / "save"（小端字节序）
    private static readonly byte[] LoadSignature = [0x6C, 0x6F, 0x61, 0x64];
    private static readonly byte[] SaveSignature = [0x73, 0x61, 0x76, 0x65];

    // 固件升级窗口内的参数写入属于高优先级操作，固件升级模式下仍允许发送。
    private static readonly SdoRequestOptions FirmwareWriteOptions =
        new(Priority: SdoPriority.High, Owner: "Firmware.ParamImport");

    private readonly ISdoClient _sdo;
    private readonly Func<ushort, byte, ParameterDefinition?> _definitionLookup;

    public MotorParamImportService(ISdoClient sdo, Func<ushort, byte, ParameterDefinition?>? definitionLookup = null)
    {
        _sdo = sdo;
        _definitionLookup = definitionLookup ?? LookupInRegistry;
    }

    private static ParameterDefinition? LookupInRegistry(ushort index, byte subIndex) =>
        ParameterRegistry.Current.FirstOrDefault(d => d.Index == index && d.SubIndex == subIndex);

    /// <summary>
    /// 对勾选的站号并发下发方向清除指令（对应 HJM52.list / HJM60.list 的两帧命令）。
    /// </summary>
    public async Task<IReadOnlyList<MotorParamOperationResult>> SendDirectionClearAsync(
        IReadOnlyList<byte> nodeIds, MotorDirection direction,
        Action<byte, string>? onStatus = null, CancellationToken ct = default)
    {
        var tasks = nodeIds.Select(nodeId => SendDirectionClearSingleAsync(nodeId, direction, onStatus, ct));
        return await Task.WhenAll(tasks);
    }

    private async Task<MotorParamOperationResult> SendDirectionClearSingleAsync(
        byte nodeId, MotorDirection direction, Action<byte, string>? onStatus, CancellationToken ct)
    {
        var label = direction == MotorDirection.Forward ? "同向" : "反向";
        try
        {
            onStatus?.Invoke(nodeId, $"下发{label}方向设置...");

            var directionValue = direction == MotorDirection.Forward ? (byte)0x00 : (byte)0x01;
            var r1 = await _sdo.WriteAsync(nodeId, new OdAddress(IndexMotorDirection, 0x00), [directionValue], FirmwareWriteOptions, ct);
            if (!r1.Success)
                return new MotorParamOperationResult(nodeId, false, $"写入 0x2001:00 失败: {r1.AbortCode}");

            await Task.Delay(DirectionDelayMs, ct);

            var restoreSubIndex = direction == MotorDirection.Forward ? (byte)0x01 : (byte)0x04;
            var r2 = await _sdo.WriteAsync(nodeId, new OdAddress(IndexRestoreParameters, restoreSubIndex), LoadSignature, FirmwareWriteOptions, ct);
            if (!r2.Success)
                return new MotorParamOperationResult(nodeId, false, $"写入 0x1011:{restoreSubIndex:X2} 失败: {r2.AbortCode}");

            onStatus?.Invoke(nodeId, $"{label}方向清除完成");
            return new MotorParamOperationResult(nodeId, true, $"{label}方向清除完成");
        }
        catch (OperationCanceledException)
        {
            onStatus?.Invoke(nodeId, "已停止");
            return new MotorParamOperationResult(nodeId, false, "已取消");
        }
        catch (Exception ex)
        {
            onStatus?.Invoke(nodeId, $"方向清除失败: {ex.Message}");
            return new MotorParamOperationResult(nodeId, false, ex.Message);
        }
    }

    /// <summary>
    /// 多轴并发导入 CSV 参数并保存。各轴互不影响，单轴失败不阻塞其他轴。
    /// </summary>
    public async Task<IReadOnlyList<MotorParamOperationResult>> ImportBatchAsync(
        IReadOnlyList<(byte NodeId, string CsvFilePath)> tasks,
        Action<MotorParamProgress>? onProgress = null,
        CancellationToken ct = default)
    {
        var running = tasks.Select(t => ImportSingleAsync(t.NodeId, t.CsvFilePath, onProgress, ct));
        return await Task.WhenAll(running);
    }

    /// <summary>
    /// 导入单轴 CSV 参数：按对象字典数据类型编码，最后发送 EEPROM 保存。
    /// 0x2026(从站号)/0x2027(通信波特率) 延后到末尾写入，避免中途断连。
    /// </summary>
    public async Task<MotorParamOperationResult> ImportSingleAsync(
        byte nodeId, string csvFilePath,
        Action<MotorParamProgress>? onProgress = null, CancellationToken ct = default)
    {
        try
        {
            onProgress?.Invoke(new MotorParamProgress(nodeId, 0, "解析参数文件...", 0, 0));
            var entries = MotorParamFileResolver.ParseCsv(csvFilePath);
            if (entries.Count == 0)
                return new MotorParamOperationResult(nodeId, false, "CSV 文件中没有有效参数");

            // OrderBy 为稳定排序：普通参数按文件顺序，站号/波特率排在最后
            var ordered = entries.OrderBy(e => IsDeferredParameter(e.Index) ? 1 : 0).ToList();
            var total = ordered.Count;
            var written = 0;

            foreach (var entry in ordered)
            {
                ct.ThrowIfCancellationRequested();

                var payload = EncodeEntry(entry);
                var result = await _sdo.WriteAsync(nodeId, new OdAddress(entry.Index, entry.SubIndex), payload, FirmwareWriteOptions, ct);
                if (!result.Success)
                    return new MotorParamOperationResult(nodeId, false,
                        $"写入 0x{entry.Index:X4}:{entry.SubIndex:X2} 失败: {result.AbortCode}", written, total);

                written++;
                var percent = (int)(written * 95.0 / total);
                onProgress?.Invoke(new MotorParamProgress(nodeId, percent,
                    $"写入 0x{entry.Index:X4} ({written}/{total})", written, total));
            }

            ct.ThrowIfCancellationRequested();
            onProgress?.Invoke(new MotorParamProgress(nodeId, 98, "保存到 EEPROM (0x1010:01)...", written, total));
            var save = await _sdo.WriteAsync(nodeId, new OdAddress(IndexStoreParameters, 0x01), SaveSignature, FirmwareWriteOptions, ct);
            if (!save.Success)
                return new MotorParamOperationResult(nodeId, false, $"保存到 EEPROM 失败: {save.AbortCode}", written, total);

            onProgress?.Invoke(new MotorParamProgress(nodeId, 100, $"导入并保存成功（{written} 项）", written, total));
            return new MotorParamOperationResult(nodeId, true, "导入并保存成功", written, total);
        }
        catch (OperationCanceledException)
        {
            onProgress?.Invoke(new MotorParamProgress(nodeId, 0, "已停止", 0, 0));
            return new MotorParamOperationResult(nodeId, false, "已取消");
        }
        catch (Exception ex)
        {
            onProgress?.Invoke(new MotorParamProgress(nodeId, 0, $"导入失败: {ex.Message}", 0, 0));
            return new MotorParamOperationResult(nodeId, false, ex.Message);
        }
    }

    /// <summary>站号与通信波特率需要最后写入，避免后续参数无法访问。</summary>
    public static bool IsDeferredParameter(ushort index) =>
        index is IndexSlaveStationId or IndexCommBaudRate;

    private byte[] EncodeEntry(MotorParamEntry entry)
    {
        var definition = _definitionLookup(entry.Index, entry.SubIndex);
        if (definition is not null)
            return EncodeValue(entry.Value, definition.DataType);

        // 对象字典未定义时按数值范围回退：16 位优先，超出则 32 位
        return entry.Value is >= short.MinValue and <= ushort.MaxValue
            ? entry.Value < 0
                ? BitConverter.GetBytes((short)entry.Value)
                : BitConverter.GetBytes((ushort)entry.Value)
            : BitConverter.GetBytes(entry.Value);
    }

    private static byte[] EncodeValue(int value, ParameterDataType type) => type switch
    {
        ParameterDataType.Int8 => [(byte)(sbyte)value],
        ParameterDataType.UInt8 => [(byte)value],
        ParameterDataType.Int16 => BitConverter.GetBytes((short)value),
        ParameterDataType.UInt16 => BitConverter.GetBytes((ushort)value),
        ParameterDataType.UInt32 => BitConverter.GetBytes((uint)value),
        _ => BitConverter.GetBytes(value)
    };
}
