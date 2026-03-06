using MotorTester.Core.Abstractions;
using MotorTester.Core.Protocols;

namespace MotorTester.Core.Parameters;

/// <summary>参数读写进度回调</summary>
public record ParameterProgress(int Current, int Total, string ParameterName);

/// <summary>参数服务：基于 SdoClient 批量读取 / 单条写入</summary>
public class ParameterService
{
    private readonly ISdoClient _sdo;
    public ISdoClient Sdo => _sdo;

    public ParameterService(ISdoClient sdo) => _sdo = sdo;

    /// <summary>读取单个参数，返回原始 int 值；失败返回 null</summary>
    public async Task<long?> ReadAsync(byte nodeId, ParameterDefinition param,
        CancellationToken ct = default)
    {
        var r = await _sdo.ReadAsync(nodeId, new OdAddress(param.Index, param.SubIndex), ct);
        if (!r.Success || r.Data is null || r.Data.Length == 0) return null;
        return DecodeValue(r.Data, param.DataType);
    }

    /// <summary>写入单个参数；返回是否成功</summary>
    public async Task<bool> WriteAsync(byte nodeId, ParameterDefinition param, long value,
        CancellationToken ct = default)
    {
        byte[] data = EncodeValue(value, param.DataType);
        var r = await _sdo.WriteAsync(nodeId, new OdAddress(param.Index, param.SubIndex), data, ct);
        return r.Success;
    }

    /// <summary>批量读取所有参数，通过 progress 回调报告进度。
    /// 每个参数独立容错：读取失败标记 null，不阻塞后续参数。</summary>
    public async Task<Dictionary<(ushort Index, byte SubIndex), long?>> ReadAllAsync(
        byte nodeId,
        IReadOnlyList<ParameterDefinition> parameters,
        IProgress<ParameterProgress>? progress = null,
        CancellationToken ct = default)
    {
        var result = new Dictionary<(ushort, byte), long?>();
        for (int i = 0; i < parameters.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var param = parameters[i];
            progress?.Report(new ParameterProgress(i + 1, parameters.Count, param.Name));
            try
            {
                result[(param.Index, param.SubIndex)] = await ReadAsync(nodeId, param, ct);
            }
            catch (OperationCanceledException)
            {
                throw; // 取消操作向上传播
            }
            catch
            {
                result[(param.Index, param.SubIndex)] = null; // 其他异常：标记失败，继续下一个
            }
        }
        return result;
    }

    private static long DecodeValue(byte[] data, ParameterDataType type)
    {
        // 补齐到 4 字节
        if (data.Length < 4)
        {
            var buf = new byte[4];
            data.CopyTo(buf, 0);
            data = buf;
        }
        return type switch
        {
            ParameterDataType.Int8   => (sbyte)data[0],
            ParameterDataType.UInt8  => data[0],
            ParameterDataType.Int16  => BitConverter.ToInt16(data, 0),
            ParameterDataType.UInt16 => BitConverter.ToUInt16(data, 0),
            ParameterDataType.UInt32 => BitConverter.ToUInt32(data, 0),
            _                        => BitConverter.ToInt32(data, 0),
        };
    }

    private static byte[] EncodeValue(long value, ParameterDataType type) => type switch
    {
        ParameterDataType.Int8   => [(byte)(sbyte)value],
        ParameterDataType.UInt8  => [(byte)value],
        ParameterDataType.Int16  => BitConverter.GetBytes((short)value),
        ParameterDataType.UInt16 => BitConverter.GetBytes((ushort)value),
        ParameterDataType.UInt32 => BitConverter.GetBytes((uint)value),
        _                        => BitConverter.GetBytes((int)value),
    };
}
