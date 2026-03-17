
#ifndef __crc__
#define __crc__

#include "sys.h"

uint16_t getCRC16 (uint8_t *pData,uint32_t usDataLen);
uint16_t getCRC16tt (uint8_t *pData,uint32_t usDataLen);
extern uint8_t uchCRCHi;  // CRC  高字节初始化                      
extern uint8_t uchCRCLo;  // CRC  低字节初始化 
#endif
