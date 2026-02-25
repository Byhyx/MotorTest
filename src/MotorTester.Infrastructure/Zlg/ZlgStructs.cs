using System.Runtime.InteropServices;

namespace MotorTester.Infrastructure.Zlg;

[StructLayout(LayoutKind.Sequential)]
public struct VCI_BOARD_INFO
{
    public ushort hw_Version;
    public ushort fw_Version;
    public ushort dr_Version;
    public ushort in_Version;
    public ushort irq_Num;
    public byte can_Num;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)] public byte[] str_Serial_Num;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 40)] public byte[] str_hw_Type;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]  public byte[] Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VCI_CAN_OBJ
{
    public uint   ID;
    public uint   TimeStamp;
    public byte   TimeFlag;
    public byte   SendType;
    public byte   RemoteFlag;
    public byte   ExternFlag;
    public byte   DataLen;
    public fixed byte Data[8];
    public fixed byte Reserved[3];
}

[StructLayout(LayoutKind.Sequential)]
public struct VCI_INIT_CONFIG
{
    public uint AccCode;
    public uint AccMask;
    public uint Reserved;
    public byte Filter;
    public byte Timing0;
    public byte Timing1;
    public byte Mode;
}
