using System.Runtime.InteropServices;

namespace MotorTester.Infrastructure.Zlg;

internal static class ZlgNative
{
    private const string DllName = "ControlCAN.dll";

    [DllImport(DllName)] internal static extern uint VCI_OpenDevice(uint DeviceType, uint DeviceInd, uint Reserved);
    [DllImport(DllName)] internal static extern uint VCI_CloseDevice(uint DeviceType, uint DeviceInd);
    [DllImport(DllName)] internal static extern uint VCI_InitCAN(uint DeviceType, uint DeviceInd, uint CANInd, ref VCI_INIT_CONFIG pInitConfig);
    [DllImport(DllName)] internal static extern uint VCI_StartCAN(uint DeviceType, uint DeviceInd, uint CANInd);
    [DllImport(DllName)] internal static extern uint VCI_ClearBuffer(uint DeviceType, uint DeviceInd, uint CANInd);
    [DllImport(DllName)] internal static extern uint VCI_ConnectDevice(uint DevType, uint DevIndex);
    [DllImport(DllName)] internal static extern unsafe uint VCI_Transmit(uint DeviceType, uint DeviceInd, uint CANInd, VCI_CAN_OBJ* pSend, uint Len);
    [DllImport(DllName)] internal static extern unsafe uint VCI_Receive(uint DeviceType, uint DeviceInd, uint CANInd, VCI_CAN_OBJ* pReceive, uint Len, int WaitTime);
}
