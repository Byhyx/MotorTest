namespace MotorTester.Core.Protocols;

/// <summary>CIA402 状态字 (0x6041) 状态机状态</summary>
public enum Cia402State
{
    Unknown,
    NotReadyToSwitchOn,   // xxxx xxxx x0xx 0000
    SwitchOnDisabled,     // xxxx xxxx x1xx 0000
    ReadyToSwitchOn,      // xxxx xxxx x01x 0001
    SwitchedOn,           // xxxx xxxx x01x 0011
    OperationEnabled,     // xxxx xxxx x01x 0111
    QuickStopActive,      // xxxx xxxx x00x 0111
    FaultReactionActive,  // xxxx xxxx x00x 1111
    Fault                 // xxxx xxxx x00x 1000
}

/// <summary>CIA402 控制字 (0x6040) 命令位</summary>
[Flags]
public enum Cia402ControlWord : ushort
{
    SwitchOn        = 0x0001,
    EnableVoltage   = 0x0002,
    QuickStop       = 0x0004,
    EnableOperation = 0x0008,
    FaultReset      = 0x0080,
    Halt            = 0x0100,
    // 预定义命令组合
    Shutdown        = EnableVoltage | QuickStop,                          // 0x0006
    SwitchOnCmd     = SwitchOn | EnableVoltage | QuickStop,               // 0x0007
    EnableOp        = SwitchOn | EnableVoltage | QuickStop | EnableOperation, // 0x000F
    DisableVoltage  = 0x0000,
    QuickStopCmd    = EnableVoltage,                                      // 0x0002
}

/// <summary>CIA402 操作模式 (0x6060)</summary>
public enum Cia402Mode : sbyte
{
    ProfilePosition  = 1,
    Velocity         = 2,
    ProfileVelocity  = 3,
    ProfileTorque    = 4,
    Homing           = 6,
    Interpolated     = 7,
    CyclicSyncPos    = 8,
    CyclicSyncVel    = 9,
    CyclicSyncTorque = 10
}

/// <summary>解析 CIA402 状态字</summary>
public static class Cia402StatusWord
{
    public static Cia402State Decode(ushort sw)
    {
        // 按 CIA402 Table 30 状态机解码
        if ((sw & 0x004F) == 0x0000) return Cia402State.NotReadyToSwitchOn;
        if ((sw & 0x004F) == 0x0040) return Cia402State.SwitchOnDisabled;
        if ((sw & 0x006F) == 0x0021) return Cia402State.ReadyToSwitchOn;
        if ((sw & 0x006F) == 0x0023) return Cia402State.SwitchedOn;
        if ((sw & 0x006F) == 0x0027) return Cia402State.OperationEnabled;
        if ((sw & 0x006F) == 0x0007) return Cia402State.QuickStopActive;
        if ((sw & 0x004F) == 0x000F) return Cia402State.FaultReactionActive;
        if ((sw & 0x004F) == 0x0008) return Cia402State.Fault;
        return Cia402State.Unknown;
    }

    public static bool IsTargetReached(ushort sw)  => (sw & 0x0400) != 0;
    public static bool IsWarning(ushort sw)         => (sw & 0x0080) != 0;
    public static bool IsRemote(ushort sw)          => (sw & 0x0200) != 0;
    public static bool IsInternalLimitActive(ushort sw) => (sw & 0x0800) != 0;
}
