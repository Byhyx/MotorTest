namespace MotorTester.Core.Protocols;

/// <summary>CANopen NMT 节点状态 (CIA301 §7.3.2)</summary>
public enum NmtState
{
    Unknown,
    Initializing,
    PreOperational,
    Operational,
    Stopped
}

/// <summary>CANopen NMT 命令码</summary>
public enum NmtCommand : byte
{
    StartRemoteNode    = 0x01,
    StopRemoteNode     = 0x02,
    EnterPreOperational = 0x80,
    ResetNode          = 0x81,
    ResetCommunication = 0x82
}

/// <summary>SDO 中止码 (CIA301 §7.2.4.3)</summary>
public enum SdoAbortCode : uint
{
    None                    = 0x00000000,
    ToggleBitNotAlternated  = 0x05030000,
    SdoProtocolTimedOut     = 0x05040000,
    CommandSpecifierUnknown = 0x05040001,
    InvalidBlockSize        = 0x05040002,
    InvalidSequenceNumber   = 0x05040003,
    OutOfMemory             = 0x05040005,
    UnsupportedAccess       = 0x06010000,
    WriteOnlyObject         = 0x06010001,
    ReadOnlyObject          = 0x06010002,
    ObjectDoesNotExist      = 0x06020000,
    ObjectCannotBeMapped    = 0x06040041,
    PdoLengthExceeded       = 0x06040042,
    ParameterIncompatible   = 0x06040043,
    InternalIncompatibility = 0x06040047,
    HardwareError           = 0x06060000,
    WrongLength             = 0x06070010,
    TooLong                 = 0x06070012,
    TooShort                = 0x06070013,
    SubIndexDoesNotExist    = 0x06090011,
    ValueRangeExceeded      = 0x06090030,
    ValueTooHigh            = 0x06090031,
    ValueTooLow             = 0x06090032,
    MaxLessThanMin          = 0x06090036,
    ResourceNotAvailable    = 0x060A0023,
    GeneralError            = 0x08000000,
    DataTransferError       = 0x08000020,
    LocalControlError       = 0x08000021,
    DeviceStateError        = 0x08000022,
    ObjectDictionaryError   = 0x08000023,
    NoDataAvailable         = 0x08000024
}

/// <summary>SDO 操作结果</summary>
public class SdoResult
{
    public bool Success { get; init; }
    public SdoAbortCode AbortCode { get; init; }
    public byte[]? Data { get; init; }

    public static SdoResult Ok(byte[] data) => new() { Success = true, Data = data };
    public static SdoResult Fail(SdoAbortCode code) => new() { Success = false, AbortCode = code };
}

/// <summary>CANopen 对象字典条目地址</summary>
public readonly record struct OdAddress(ushort Index, byte SubIndex)
{
    public override string ToString() => $"0x{Index:X4}:{SubIndex:X2}";
}
