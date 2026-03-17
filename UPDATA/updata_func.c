/*
 * @Author: your name
 * @Date: 2021-12-06 10:21:04
 * @LastEditTime: 2021-12-06 16:38:50
 * @LastEditors: Please set LastEditors
 * @Description: 打开koroFileHeader查看配置 进行设置: https://github.com/OBKoro1/koro1FileHeader/wiki/%E9%85%8D%E7%BD%AE
 * @FilePath: \升级接口\UPDATA\updata_func.c
 */

#include <stdio.h>
#include <string.h>
#include "updata_func.h"
#include "stdio.h"
#include "crc.h"

uint32_t filesize; //文件大小
//------------------发送文件的size大小------------------//
void Send_Filesize(uint8_t nodeid, uint32_t filesize)
{
    uint8_t Sendbuff[8];

    Sendbuff[0] = 0x23;
    Sendbuff[1] = 0x00;
    Sendbuff[2] = 0x23;
    Sendbuff[3] = 0x01;
    Sendbuff[4] = filesize;
    Sendbuff[5] = filesize >> 8;
    Sendbuff[6] = filesize >> 16;
    Sendbuff[7] = filesize >> 24;

    //------------------------------//
    //noid_id->节点ID
    //sendbuff->数据
    //8->发送的数据长度

    //Send_Data(nodeid , Sendbuff, 8);
    //------------------------------//
}

//------------------接收文件的size大小------------------//
uint32_t CAN_Receive_Filesize(uint8_t node_id)
{
    uint32_t size = 0;  //获取返回的size
    uint32_t times = 0; //累加超时次数
    uint8_t receivebuff[8];

    while (1)
    {

        if (Receive_data(0x580 + node_id, receivebuff, 8) != 0)
        {
            if (receivebuff[0] == 0x60 && receivebuff[1] == 0x00 && receivebuff[2] == 0x23 && receivebuff[3] == 0x01)
            {
                size = size | receivebuff[7];
                size = size << 8;
                size = size | receivebuff[6];
                size = size << 8;
                size = size | receivebuff[5];
                size = size << 8;
                size = size | receivebuff[4];
                return size;
            }
        }

        if (times > 5000000)
        {
            return 0;
        }

        times++;
    }
}

//------------------发送文件实际data------------------//
void CAN_Send_Filedata(uint8_t node_id, uint8_t *data)
{
    uint8_t Sendbuff[8];

    Sendbuff[0] = 0x23;
    Sendbuff[1] = 0x00;
    Sendbuff[2] = 0x23;
    Sendbuff[3] = 0x02;

    memcpy(&Sendbuff[4], data, 4);
    //------------------------------//
    //noid_id->节点ID
    //sendbuff->数据
    //8->发送的数据长度

    //Send_Data(nodeid , Sendbuff, 8);
    //------------------------------//
}

//------------------接收文件发送次数------------------//
uint32_t CAN_Receive_Filedata(uint8_t node_id)
{
    uint32_t times = 0;
     uint8_t receivebuff[8];
    if (Receive_data(0x580 + node_id, receivebuff, 8) != 0)
    {
        if (receivebuff[0] == 0x60 && receivebuff[1] == 0x00 && receivebuff[2] == 0x23 && receivebuff[3] == 0x02)
        {
            times = times | receivebuff[7];
            times = times << 8;
            times = times | receivebuff[6];
            times = times << 8;
            times = times | receivebuff[5];
            times = times << 8;
            times = times | receivebuff[4];
            return times;
        }
    }
    return 0;
}

//------------------发送文件CRC------------------//
void Send_FileCRC(uint8_t node_id, uint16_t crc)
{
    uint8_t Sendbuff[8];
    Sendbuff[0] = 0x23;
    Sendbuff[1] = 0x00;
    Sendbuff[2] = 0x23;
    Sendbuff[3] = 0x03;
    Sendbuff[4] = crc;
    Sendbuff[5] = crc >> 8;
    Sendbuff[6] = 0x00;
    Sendbuff[7] = 0x00;

    //------------------------------//
    //noid_id->节点ID
    //sendbuff->数据
    //8->发送的数据长度

    //Send_Data(nodeid , Sendbuff, 8);
    //------------------------------//
}

//------------------接收文件CRC------------------//
uint16_t Check_FileCRC(uint8_t node_id)
{
    uint16_t crc_value = 0;
    uint32_t times = 0; //累加超时次数
     uint8_t receivebuff[8];

    while (1)
    {
        if (Receive_data(0x580 + node_id, receivebuff, 8) != 0)
        {
            if (receivebuff[0] == 0x60 && receivebuff[1] == 0x00 && receivebuff[2] == 0x23 && receivebuff[3] == 0x03)
            {
                crc_value = crc_value | receivebuff[5];
                crc_value = crc_value << 8;
                crc_value = crc_value | receivebuff[4];
                return crc_value;
            }

            if (receivebuff[0] == 0x80 && receivebuff[1] == 0x00 && receivebuff[2] == 0x23 && receivebuff[3] == 0x03)
            {
                //-----CRC错误-----//
                return 0;
            }

        }

       if (times > 5000000)
        {
            return 0;
        }

        times++;
    }
}

//***************升级流程***************//
int Updata_Process()
{
    uint8_t nodeid = 2;
    uint32_t num = 0;       //记录当前的次数
    uint32_t consult = 0;   //商
    uint32_t remainder = 0; //余数
    uint16_t crc_res = 0;   //crc数值

    //--------------把xxx.bin文件内容保存到binbuff--------------//
    uint8_t binbuff[filesize]; //存放文件内容的buff
    crc_res = getCRC16tt(binbuff, filesize);
    //--------------把xxx.bin文件内容保存到binbuff--------------//

    //--------------步骤一：向下位机发送升级文件大小--------------//
    Send_Filesize(nodeid, filesize);
    //--------------步骤一：向下位机发送升级文件大小--------------//
    if (CAN_Receive_Filesize(nodeid) == filesize)
    {
        //--------------步骤二：进行文件内容交互--------------//
        consult = filesize / 4;
        remainder = filesize % 4;

        for (num = 0; num < consult; num++)
        {
            CAN_Send_Filedata(nodeid, &binbuff[num * 4]);
            while (CAN_Receive_Filedata(nodeid) != (num + 1))
                ;
        }

        if (remainder != 0)
        {
            uint8_t bufftemp[4];
            memcpy(bufftemp, &binbuff[num * 4], remainder);
            memset(&bufftemp[remainder], 0, 4 - remainder);
            CAN_Send_Filedata(nodeid, &bufftemp[0]);
            while (CAN_Receive_Filedata(nodeid) != (num + 1))
                ;
        }

        //--------------步骤二：进行文件内容交互--------------//

        //--------------步骤三：进行文件内容CRC校验--------------//
        Send_FileCRC(nodeid, crc_res);
        if (Check_FileCRC(nodeid) == crc_res)
        {
            //升级成功
            return 0;
        }
        else
        {
            //升级失败()
            return -1;
        }
        //--------------步骤三：进行文件内容CRC校验--------------//
    }
}