"""
生成 parameters.csv 参数表文件。
用法：python tools/generate_parameters_csv.py
输出：src/MotorTester.Wpf/parameters.csv
"""

import csv
import os

# 列定义：Index(hex), SubIndex(hex), Name, DataType, Access, Effect, MinValue, MaxValue, DefaultValue, Unit
# DataType: Int8/UInt8/Int16/UInt16/Int32/UInt32
# Access:   RW / RO / WO
# Effect:   Immediate / PowerCycle

PARAMS = [
    # Index    Sub  Name                        DataType  Access  Effect        Min   Max   Default  Unit
    ("0x2000", "0", "密码",                     "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2001", "0", "电机代码",                 "Int32",  "RO",   "Immediate",  "",   "",   "",      ""),
    ("0x2002", "0", "齿轮比分子",               "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2003", "0", "齿轮比分母",               "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2004", "0", "编码器设置",               "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2006", "0", "零点偏移值",               "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2009", "0", "额定转速",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      "rpm"),
    ("0x200A", "0", "额定电流",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      "×0.1A"),
    ("0x200B", "0", "额定转矩",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x200C", "0", "电机极数",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x200D", "0", "转子惯量",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x200E", "0", "找零电流",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2010", "0", "负载惯量比",               "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2011", "0", "位置比例增益",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2012", "0", "速度比例增益",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2013", "0", "速度积分",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2014", "0", "转矩比例增益",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2015", "0", "转矩积分",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2016", "0", "速度检测滤波系数",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2017", "0", "转矩滤波系数",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2018", "0", "最高转速",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      "rpm"),
    ("0x2019", "0", "转矩限制",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      "%"),
    ("0x201C", "0", "速度加速时间",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x201D", "0", "速度减速时间",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2021", "0", "位置跟随误差过大阈值",     "Int32",  "RW",   "Immediate",  "",   "",   "",      "pulse"),
    ("0x2022", "0", "超速报警阈值",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "rpm"),
    ("0x2023", "0", "驱动器过载时间",           "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2024", "0", "电机过载检测时间",         "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2025", "0", "电机方向取反",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2026", "0", "从站号",                   "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2027", "0", "通信波特率",               "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2029", "0", "应答延时",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x202E", "0", "CANopen同步帧超时系数",    "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x202F", "0", "CANopen同步误差过大阈值",  "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2030", "0", "CANopen同步时钟修正量",    "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2031", "0", "抱闸开启延时时间",         "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2032", "0", "抱闸关闭延时时间",         "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2033", "0", "电机静止时制动动作延时",   "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2034", "0", "堵转回零转矩",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2036", "0", "堵转检测时间",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x203A", "0", "控制模式",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x203B", "0", "强制使能",                 "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x203C", "0", "母线电压系数",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x203D", "0", "电流电压比值系数",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x203F", "0", "驱动开关频率",             "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2048", "0", "线圈温度峰值",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "°C"),
    ("0x2049", "0", "模块温度峰值",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "°C"),
    ("0x204B", "0", "末端减速比",               "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2051", "0", "电机过载时间",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x2053", "0", "电机过载起始检测点转矩",   "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2054", "0", "电机过载特征点转矩",       "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2055", "0", "驱动器过载检测点",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2056", "0", "死区时间",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2057", "0", "抱闸模式",                 "Int32",  "RW",   "PowerCycle", "",   "",   "",      ""),
    ("0x2058", "0", "手动抱闸开关",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2059", "0", "PWM抱闸开启电压",          "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x205A", "0", "PWM抱闸占空比切换时间",    "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x205B", "0", "PWM抱闸保持电压",          "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x205C", "0", "欠压报警阈值",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x205F", "0", "弱磁速度下限",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "rpm"),
    ("0x2060", "0", "弱磁速度上限",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "rpm"),
    ("0x2061", "0", "弱磁电流强度",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2062", "0", "过压报警值",               "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2065", "0", "增益自适应开关",           "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x2066", "0", "增益自适应起始转速",       "Int32",  "RW",   "Immediate",  "",   "",   "",      "rpm"),
    ("0x206A", "0", "速度环比例最大值",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x206B", "0", "速度环积分最小值",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x206C", "0", "电流环比例最大值",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x206D", "0", "电流环积分最小值",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x300A", "0", "报警显示",                 "Int32",  "RO",   "Immediate",  "",   "",   "",      ""),
    ("0x605A", "0", "快速停机方式选择",         "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
    ("0x6085", "0", "快速停机时间",             "Int32",  "RW",   "Immediate",  "",   "",   "",      "ms"),
    ("0x1029", "0", "通信错误行为",             "Int32",  "RW",   "Immediate",  "",   "",   "",      ""),
]

HEADER = ["Index", "SubIndex", "Name", "DataType", "Access", "Effect",
          "MinValue", "MaxValue", "DefaultValue", "Unit"]

output_path = os.path.join(os.path.dirname(__file__), "..",
                           "src", "MotorTester.Wpf", "parameters.csv")
output_path = os.path.normpath(output_path)

with open(output_path, "w", newline="", encoding="utf-8-sig") as f:
    writer = csv.writer(f)
    writer.writerow(HEADER)
    for row in PARAMS:
        writer.writerow(row)

print(f"已生成 {len(PARAMS)} 条参数 -> {output_path}")
