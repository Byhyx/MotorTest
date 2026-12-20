namespace MotorTester.Core.Parameters;

/// <summary>参数生效方式</summary>
public enum ParameterEffect { Immediate, PowerCycle }

/// <summary>参数读写权限</summary>
public enum ParameterAccess { ReadOnly, WriteOnly, ReadWrite }

/// <summary>参数数据类型</summary>
public enum ParameterDataType { Int8, UInt8, Int16, UInt16, Int32, UInt32 }

/// <summary>对象字典参数定义（静态元数据，不含当前值）</summary>
public class ParameterDefinition
{
    public ushort Index    { get; init; }
    public byte   SubIndex { get; init; }
    public string Name     { get; init; } = "";
    public ParameterDataType DataType { get; init; } = ParameterDataType.Int32;
    public ParameterAccess   Access   { get; init; } = ParameterAccess.ReadWrite;
    public ParameterEffect   Effect   { get; init; } = ParameterEffect.Immediate;
    public long?  MinValue    { get; init; }
    public long?  MaxValue    { get; init; }
    public long?  DefaultValue{ get; init; }
    public string Unit        { get; init; } = "";
    public string Category    { get; init; } = "";
    public string Remark      { get; init; } = "";

    /// <summary>地址字符串，如 0x2000/0x00</summary>
    public string AddressText => SubIndex == 0
        ? $"0x{Index:X4}"
        : $"0x{Index:X4}/0x{SubIndex:X2}";

    /// <summary>字节长度</summary>
    public int ByteLength => DataType switch
    {
        ParameterDataType.Int8  or ParameterDataType.UInt8  => 1,
        ParameterDataType.Int16 or ParameterDataType.UInt16 => 2,
        _ => 4
    };
}
