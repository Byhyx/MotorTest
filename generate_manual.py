#!/usr/bin/env python3
# -*- coding: utf-8 -*-
from docx import Document
from docx.shared import Pt, RGBColor, Inches
from docx.enum.text import WD_ALIGN_PARAGRAPH

def create_cn_manual():
    doc = Document()

    # 封面
    title = doc.add_paragraph()
    title.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = title.add_run('MotorTester 电机测试软件\n使用手册')
    run.font.size = Pt(28)
    run.font.bold = True

    doc.add_paragraph('\n\n')
    version = doc.add_paragraph()
    version.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = version.add_run('版本 v1.0\n2026年3月')
    run.font.size = Pt(14)

    doc.add_page_break()

    # 1. 软件概述
    doc.add_heading('1. 软件概述', 1)
    doc.add_heading('1.1 产品简介', 2)
    doc.add_paragraph('MotorTester是一款基于CANopen协议的伺服电机测试软件，支持通过ZLG USBCAN2适配器对符合CIA301/CIA402标准的伺服驱动器进行控制、监测和耐久测试。')

    doc.add_heading('1.2 主要功能', 2)
    features = [
        'CAN总线通信：支持125K~1000K波特率，双通道',
        'CANopen协议：NMT管理、SDO读写、PDO实时数据',
        '多节点管理：最多127个节点，独立工作区',
        '电机控制：速度/位置/力矩模式，JOG点动，往复运动',
        '参数管理：73个对象字典参数在线读写',
        '实时监控：9路数据趋势图，可配置采集周期',
        '测试序列：耐久测试，阈值监测，数据记录',
        'Modbus RTU：外部负载控制，带载序列测试',
        '上下电测试：自动化电源循环测试',
        'PDO配置：TPDO/RPDO自定义映射'
    ]
    for f in features:
        doc.add_paragraph(f, style='List Bullet')

    doc.add_heading('1.3 技术规格', 2)
    doc.add_paragraph('开发框架：.NET 9.0 + WPF')
    doc.add_paragraph('协议标准：CANopen CIA301 / CIA402')
    doc.add_paragraph('硬件接口：ZLG USBCAN2 (x64)')
    doc.add_paragraph('操作系统：Windows 10/11 (x64)')

    # 2. 系统要求与安装
    doc.add_page_break()
    doc.add_heading('2. 系统要求与安装', 1)
    doc.add_heading('2.1 硬件要求', 2)
    doc.add_paragraph('ZLG USBCAN2适配器（x64驱动）')
    doc.add_paragraph('USB 2.0端口')
    doc.add_paragraph('CAN总线连接线缆')
    doc.add_paragraph('（可选）RS485转USB适配器（用于Modbus RTU功能）')

    doc.add_heading('2.2 软件要求', 2)
    doc.add_paragraph('Windows 10/11 (x64)')
    doc.add_paragraph('.NET 9.0 Runtime（软件已内置，无需单独安装）')

    doc.add_heading('2.3 安装步骤', 2)
    steps = ['解压软件包到任意目录', '确保ControlCAN.dll与主程序在同一目录',
             '双击MotorTester.Wpf.exe启动', '首次运行会自动生成配置文件appsettings.yaml']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    # 3. 快速入门
    doc.add_page_break()
    doc.add_heading('3. 快速入门', 1)
    doc.add_heading('3.1 连接设备', 2)
    steps = ['将ZLG USBCAN2插入电脑USB口', '连接CAN总线到驱动器',
             '在软件中选择设备索引、通道、波特率', '点击"连接"按钮',
             '状态栏显示"已连接"表示成功']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    doc.add_heading('3.2 发现节点', 2)
    doc.add_paragraph('连接成功后，软件会自动监听心跳帧（0x700+NodeID）。节点上线后会自动出现在节点列表中，点击节点可切换到该节点的工作区。')

    doc.add_heading('3.3 使能电机', 2)
    steps = ['切换到"电机控制"标签页', '点击"使能"按钮',
             '等待状态变为"Operation Enabled"', '选择控制模式（速度/位置/力矩）',
             '设置目标值并启动']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    # 4. CAN总线通信
    doc.add_page_break()
    doc.add_heading('4. CAN总线通信', 1)
    doc.add_heading('4.1 连接配置', 2)
    doc.add_paragraph('设备索引：通常为0（如有多个ZLG设备可选1、2...）')
    doc.add_paragraph('CAN通道：CH0或CH1')
    doc.add_paragraph('波特率：125K / 250K / 500K / 1000K')
    doc.add_paragraph('配置会自动保存到appsettings.yaml，下次启动自动恢复。')

    doc.add_heading('4.2 连接状态监控', 2)
    doc.add_paragraph('状态栏实时显示：')
    doc.add_paragraph('• 连接状态（已连接/未连接）')
    doc.add_paragraph('• 接收帧计数（Rx）')
    doc.add_paragraph('• 发送帧计数（Tx）')
    doc.add_paragraph('• 丢帧计数（当接收缓冲区满时）')

    doc.add_heading('4.3 原始帧监控', 2)
    doc.add_paragraph('在"源数据帧诊断"页可查看所有收发帧：')
    doc.add_paragraph('• 时间戳、方向（Rx/Tx）、COB-ID、数据')
    doc.add_paragraph('• 支持开始/停止捕获')
    doc.add_paragraph('• 支持帧过滤配置（按COB-ID范围）')
    doc.add_paragraph('• 支持导出为CSV文件')

    # 5. CANopen协议
    doc.add_page_break()
    doc.add_heading('5. CANopen协议', 1)
    doc.add_heading('5.1 NMT网络管理', 2)
    doc.add_paragraph('NMT命令：')
    doc.add_paragraph('• Start (0x01)：启动节点，进入Operational状态')
    doc.add_paragraph('• Stop (0x02)：停止节点，进入Stopped状态')
    doc.add_paragraph('• Pre-Operational (0x80)：进入Pre-Op状态（用于PDO配置）')
    doc.add_paragraph('• Reset Node (0x81)：复位节点')
    doc.add_paragraph('• Reset Communication (0x82)：复位通信')

    doc.add_heading('5.2 SDO服务数据对象', 2)
    doc.add_paragraph('SDO用于读写对象字典参数：')
    doc.add_paragraph('• 读取：输入索引、子索引，点击"读取"')
    doc.add_paragraph('• 写入：输入索引、子索引、数值，点击"写入"')
    doc.add_paragraph('• 超时时间：5秒（可在设置中修改）')
    doc.add_paragraph('• 错误码会自动解析为中文描述')

    doc.add_heading('5.3 PDO过程数据对象', 2)
    doc.add_paragraph('PDO用于实时数据传输，无需请求-响应：')
    doc.add_paragraph('• TPDO（发送PDO）：驱动器→PC，实时状态数据')
    doc.add_paragraph('• RPDO（接收PDO）：PC→驱动器，控制命令')
    doc.add_paragraph('• 默认配置：TPDO1-4映射速度、位置、电流、温度等')
    doc.add_paragraph('• 支持自定义映射（见第13章）')

    # 6. 多节点管理
    doc.add_page_break()
    doc.add_heading('6. 多节点管理', 1)
    doc.add_heading('6.1 节点发现', 2)
    doc.add_paragraph('软件通过心跳帧（0x700+NodeID）自动发现节点。节点上线后：')
    doc.add_paragraph('• 自动出现在节点列表')
    doc.add_paragraph('• 自动发送NMT Start命令')
    doc.add_paragraph('• 自动配置TPDO映射')
    doc.add_paragraph('• 创建独立工作区')

    doc.add_heading('6.2 节点工作区', 2)
    doc.add_paragraph('每个节点拥有独立的工作区，包含：')
    doc.add_paragraph('• 电机控制：使能、模式切换、运动控制')
    doc.add_paragraph('• 参数管理：对象字典读写')
    doc.add_paragraph('• 趋势图表：实时数据记录')
    doc.add_paragraph('• 测试序列：耐久测试')
    doc.add_paragraph('• 上下电测试：电源循环测试')
    doc.add_paragraph('• PDO配置：自定义映射')

    doc.add_heading('6.3 并发控制', 2)
    doc.add_paragraph('同一节点：允许1个写任务+1个读任务并行')
    doc.add_paragraph('不同节点：任务完全并行，互不阻塞')
    doc.add_paragraph('写写冲突：会提示当前占用来源')

    # 7. 电机控制
    doc.add_page_break()
    doc.add_heading('7. 电机控制', 1)
    doc.add_heading('7.1 使能与去使能', 2)
    doc.add_paragraph('使能：按CIA402状态机执行 Fault Reset → Ready to Switch On → Switched On → Operation Enabled')
    doc.add_paragraph('去使能：发送控制字0x80，立即停止')
    doc.add_paragraph('故障复位：清除报警状态')

    doc.add_heading('7.2 速度模式', 2)
    doc.add_paragraph('参数设置：')
    doc.add_paragraph('• 目标速度（rpm）')
    doc.add_paragraph('• 加速时间（ms）')
    doc.add_paragraph('• 减速时间（ms）')
    doc.add_paragraph('速度正反转循环：')
    doc.add_paragraph('• 正转时间、反转时间、停止时间')
    doc.add_paragraph('• 循环次数（0=无限循环）')

    doc.add_heading('7.3 位置模式', 2)
    doc.add_paragraph('参数设置：')
    doc.add_paragraph('• 位置A、位置B（pulse）')
    doc.add_paragraph('• 运动速度（rpm）')
    doc.add_paragraph('• 到位误差（pulse）')
    doc.add_paragraph('• 循环次数')
    doc.add_paragraph('到位检测：|实际位置 - 目标位置| ≤ 到位误差')

    doc.add_heading('7.4 力矩模式', 2)
    doc.add_paragraph('参数设置：')
    doc.add_paragraph('• 目标转矩（×0.1%额定转矩）')
    doc.add_paragraph('• 最大速度限制（rpm）')
    doc.add_paragraph('• 加减速时间（ms）')

    doc.add_heading('7.5 JOG点动', 2)
    doc.add_paragraph('按住正转/反转按钮持续运动，松开立即停止。')

    doc.add_heading('7.6 回零模式', 2)
    doc.add_paragraph('堵转回零：电机反向运动直到堵转，设为原点')
    doc.add_paragraph('记录当前位置：将当前位置设为原点（写0x6064=0）')

    # 8. 参数管理
    doc.add_page_break()
    doc.add_heading('8. 参数管理', 1)
    doc.add_paragraph('参数管理页显示73个对象字典参数，包括地址、名称、当前值、范围、默认值。')

    doc.add_heading('8.1 参数读取', 2)
    doc.add_paragraph('批量读取：点击"上传所有参数"，依次读取所有参数')
    doc.add_paragraph('单个读取：双击参数行')

    doc.add_heading('8.2 参数写入', 2)
    doc.add_paragraph('编辑单元格后按Enter，立即通过SDO写入驱动器')

    doc.add_heading('8.3 参数保存', 2)
    doc.add_paragraph('点击"保存参数到驱动器"，将参数固化到EEPROM（写0x1010 sub01=0x73617665）')

    doc.add_heading('8.4 参数导出', 2)
    doc.add_paragraph('点击"导出CSV"，将当前参数表保存为CSV文件')

    # 9. 实时数据与趋势图
    doc.add_page_break()
    doc.add_heading('9. 实时数据与趋势图', 1)
    doc.add_heading('9.1 实时数据显示', 2)
    doc.add_paragraph('电机控制页右侧显示实时数据：')
    doc.add_paragraph('• 速度（rpm）、绝对位置（pulse）、转矩（%）')
    doc.add_paragraph('• 电流（A）、母线电压（V）')
    doc.add_paragraph('• 线圈温度、模块温度（℃）')
    doc.add_paragraph('• 状态字、运行模式、报警码')

    doc.add_heading('9.2 趋势图配置', 2)
    doc.add_paragraph('支持9条曲线：速度、位置、转矩、电流、电压、温度等')
    doc.add_paragraph('采集周期：10ms~1000ms可调，默认50ms')
    doc.add_paragraph('显示模式：实时模式（最近600点）/ 全程模式（等比抽样）')

    doc.add_heading('9.3 数据记录', 2)
    doc.add_paragraph('点击"开始记录"后数据写入缓冲区')
    doc.add_paragraph('点击"导出CSV"保存历史数据')
    doc.add_paragraph('支持自适应视角、手动缩放、拖动平移')

    # 10. 测试序列
    doc.add_page_break()
    doc.add_heading('10. 测试序列（耐久测试）', 1)
    doc.add_heading('10.1 模式选择', 2)
    doc.add_paragraph('支持速度模式、位置模式、力矩模式')

    doc.add_heading('10.2 阈值监测', 2)
    doc.add_paragraph('测试过程中每200ms检测：')
    doc.add_paragraph('• 电流阈值（A）')
    doc.add_paragraph('• 转矩阈值（%）')
    doc.add_paragraph('• 温度阈值（℃）')
    doc.add_paragraph('• 母线电压最小/最大阈值（V）')
    doc.add_paragraph('超过阈值会报警提示')

    doc.add_heading('10.3 数据记录', 2)
    doc.add_paragraph('勾选"记录测试数据"后自动生成CSV文件：')
    doc.add_paragraph('文件路径：TestLogs/test_yyyyMMdd_HHmmss.csv')
    doc.add_paragraph('记录字段：时间、速度、位置、转矩、电流、电压、温度、报警码等')

    doc.add_heading('10.4 配置导入导出', 2)
    doc.add_paragraph('支持将测试配置保存为JSON文件，方便复用')

    # 11. Modbus RTU带载测试
    doc.add_page_break()
    doc.add_heading('11. Modbus RTU带载测试', 1)
    doc.add_heading('11.1 连接配置', 2)
    doc.add_paragraph('串口参数：端口号、波特率（1200~115200）、从站ID')
    doc.add_paragraph('勾选"启用Modbus RTU带载测试"后才能连接')

    doc.add_heading('11.2 手动读写', 2)
    doc.add_paragraph('读取保持寄存器（FC03）：输入起始地址和数量')
    doc.add_paragraph('写入单个寄存器（FC06）：输入地址和值')

    doc.add_heading('11.3 带载序列', 2)
    doc.add_paragraph('从CSV文件加载步骤序列，格式：')
    doc.add_paragraph('Step,Register,Value,DurationS,Description')
    doc.add_paragraph('执行时按步骤依次写入寄存器，等待指定时长后进入下一步')

    doc.add_heading('11.4 记录寄存器', 2)
    doc.add_paragraph('输入逗号分隔的寄存器地址（支持0x十六进制）')
    doc.add_paragraph('测试过程中同步读取并记录到CSV（列名MB_0xXXXX）')

    # 12. 上下电测试
    doc.add_page_break()
    doc.add_heading('12. 上下电测试', 1)
    doc.add_paragraph('自动化电源循环测试，通过Modbus控制外部继电器实现上下电。')

    doc.add_heading('12.1 配置参数', 2)
    doc.add_paragraph('上电寄存器地址、上电值')
    doc.add_paragraph('下电寄存器地址、下电值')
    doc.add_paragraph('上电等待时间、下电等待时间')
    doc.add_paragraph('循环次数')

    doc.add_heading('12.2 运动模式', 2)
    doc.add_paragraph('支持位置模式和速度模式')
    doc.add_paragraph('上电后自动使能并启动运动')
    doc.add_paragraph('运动完成后自动下电')

    doc.add_heading('12.3 数据记录', 2)
    doc.add_paragraph('勾选"记录测试数据"后生成CSV文件')
    doc.add_paragraph('记录每次循环的运动数据和上下电时间')

    # 13. PDO配置
    doc.add_page_break()
    doc.add_heading('13. PDO配置', 1)
    doc.add_heading('13.1 默认配置', 2)
    doc.add_paragraph('节点上线后自动加载tpdo-mapping.json中的默认映射')
    doc.add_paragraph('TPDO1：速度、绝对位置、转矩')
    doc.add_paragraph('TPDO2：电流、母线电压、报警码')
    doc.add_paragraph('TPDO3：线圈温度、模块温度、第二编码器')
    doc.add_paragraph('TPDO4：状态字、模式显示、用户位置')

    doc.add_heading('13.2 自定义配置', 2)
    doc.add_paragraph('在PDO配置页可自定义每个PDO通道的映射：')
    doc.add_paragraph('• 对象索引、子索引、数据位长度（8/16/32 bit）')
    doc.add_paragraph('• 传输类型（异步0xFF / 同步0x01~0xF0）')
    doc.add_paragraph('• 事件定时器周期（ms）')
    doc.add_paragraph('• 禁止时间（×0.1ms）')

    doc.add_heading('13.3 配置流程', 2)
    doc.add_paragraph('1. 发送NMT Pre-Operational命令')
    doc.add_paragraph('2. 写入PDO映射参数')
    doc.add_paragraph('3. 发送NMT Start命令')
    doc.add_paragraph('4. 点击"保存参数"固化到驱动器')

    doc.add_heading('13.4 清空PDO', 2)
    doc.add_paragraph('点击"清空PDO"禁用所有PDO通道并清空映射')

    # 14. 配置文件
    doc.add_page_break()
    doc.add_heading('14. 配置文件', 1)
    doc.add_heading('14.1 appsettings.yaml', 2)
    doc.add_paragraph('主配置文件，包含：')
    doc.add_paragraph('• 连接参数（设备索引、通道、波特率）')
    doc.add_paragraph('• 协议参数（SDO超时、心跳超时）')
    doc.add_paragraph('• 里程计算参数（轮径、减速比、编码器分辨率）')
    doc.add_paragraph('• 电机控制默认值')

    doc.add_heading('14.2 tpdo-mapping.json', 2)
    doc.add_paragraph('TPDO默认映射配置，节点上线时自动加载')

    doc.add_heading('14.3 parameters.csv', 2)
    doc.add_paragraph('73个对象字典参数定义，可直接编辑')

    doc.add_heading('14.4 pdo_mappable_objects.csv', 2)
    doc.add_paragraph('56个可映射对象列表，用于PDO配置UI')

    doc.add_heading('14.5 kilometer.csv', 2)
    doc.add_paragraph('里程数据持久化文件，退出时自动保存')

    # 15. 故障排除
    doc.add_page_break()
    doc.add_heading('15. 故障排除', 1)

    doc.add_heading('15.1 无法连接设备', 2)
    doc.add_paragraph('• 检查ZLG USBCAN2是否插好')
    doc.add_paragraph('• 确认设备索引正确（通常为0）')
    doc.add_paragraph('• 检查ControlCAN.dll是否存在')
    doc.add_paragraph('• 尝试更换USB端口')

    doc.add_heading('15.2 节点不上线', 2)
    doc.add_paragraph('• 检查CAN总线连接')
    doc.add_paragraph('• 确认波特率与驱动器一致')
    doc.add_paragraph('• 检查驱动器是否发送心跳帧（0x700+NodeID）')
    doc.add_paragraph('• 查看原始帧监控是否有数据')

    doc.add_heading('15.3 SDO超时', 2)
    doc.add_paragraph('• 检查节点是否在线')
    doc.add_paragraph('• 确认对象索引正确')
    doc.add_paragraph('• 增加SDO超时时间（设置页）')
    doc.add_paragraph('• 查看错误码描述')

    doc.add_heading('15.4 电机无法使能', 2)
    doc.add_paragraph('• 检查驱动器是否有报警')
    doc.add_paragraph('• 点击"故障复位"清除报警')
    doc.add_paragraph('• 检查母线电压是否正常')
    doc.add_paragraph('• 查看状态字显示')

    # 16. 附录
    doc.add_page_break()
    doc.add_heading('16. 附录', 1)

    doc.add_heading('16.1 报警码表（部分）', 2)
    alarms = [
        ('0x0003', '欠压'),
        ('0x0004', '过压'),
        ('0x0006', '过流'),
        ('0x0008', '速度超差'),
        ('0x0009', '位置超差'),
        ('0x0017', '驱动器过载'),
        ('0x0018', '电机过载'),
        ('0x0019', '线圈温度报警'),
        ('0x0020', '模块温度报警'),
        ('0x0030', '串行通讯故障'),
        ('0x0310', 'CANopen同步信号超时')
    ]
    for code, desc in alarms:
        doc.add_paragraph(f'{code}: {desc}')

    doc.add_heading('16.2 常用对象字典地址', 2)
    objects = [
        ('0x6040', '控制字'),
        ('0x6041', '状态字'),
        ('0x6060', '操作模式'),
        ('0x6061', '模式显示'),
        ('0x6064', '用户位置'),
        ('0x60FF', '目标速度'),
        ('0x607A', '目标位置'),
        ('0x6071', '目标转矩'),
        ('0x6087', '加减速时间'),
        ('0x1010', '保存参数')
    ]
    for addr, name in objects:
        doc.add_paragraph(f'{addr}: {name}')

    doc.add_heading('16.3 技术支持', 2)
    doc.add_paragraph('如有问题，请查看docs目录下的详细文档：')
    doc.add_paragraph('• requirements.md - 完整功能需求')
    doc.add_paragraph('• development-plan.md - 架构设计')
    doc.add_paragraph('• 项目开发进度.md - 开发进度')

    doc.save('说明书/MotorTester_UserManual_CN.docx')
    print('中文手册完成')

def create_en_manual():
    doc = Document()

    # Cover
    title = doc.add_paragraph()
    title.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = title.add_run('MotorTester\nMotor Testing Software\nUser Manual')
    run.font.size = Pt(28)
    run.font.bold = True

    doc.add_paragraph('\n\n')
    version = doc.add_paragraph()
    version.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = version.add_run('Version v1.0\nMarch 2026')
    run.font.size = Pt(14)

    doc.add_page_break()

    # 1. Overview
    doc.add_heading('1. Software Overview', 1)
    doc.add_heading('1.1 Introduction', 2)
    doc.add_paragraph('MotorTester is a CANopen-based servo motor testing software that supports control, monitoring, and endurance testing of CIA301/CIA402 compliant servo drives via ZLG USBCAN2 adapter.')

    doc.add_heading('1.2 Key Features', 2)
    features = [
        'CAN Bus Communication: 125K~1000K baud rate, dual channels',
        'CANopen Protocol: NMT management, SDO read/write, PDO real-time data',
        'Multi-Node Management: Up to 127 nodes, independent workspaces',
        'Motor Control: Velocity/Position/Torque modes, JOG, reciprocating motion',
        'Parameter Management: 73 object dictionary parameters online read/write',
        'Real-time Monitoring: 9-channel trend chart, configurable sampling period',
        'Test Sequence: Endurance testing, threshold monitoring, data logging',
        'Modbus RTU: External load control, load sequence testing',
        'Power Cycle Test: Automated power cycling',
        'PDO Configuration: TPDO/RPDO custom mapping'
    ]
    for f in features:
        doc.add_paragraph(f, style='List Bullet')

    doc.add_heading('1.3 Technical Specifications', 2)
    doc.add_paragraph('Framework: .NET 9.0 + WPF')
    doc.add_paragraph('Protocol: CANopen CIA301 / CIA402')
    doc.add_paragraph('Hardware: ZLG USBCAN2 (x64)')
    doc.add_paragraph('OS: Windows 10/11 (x64)')

    # 2. System Requirements
    doc.add_page_break()
    doc.add_heading('2. System Requirements & Installation', 1)
    doc.add_heading('2.1 Hardware Requirements', 2)
    doc.add_paragraph('ZLG USBCAN2 adapter (x64 driver)')
    doc.add_paragraph('USB 2.0 port')
    doc.add_paragraph('CAN bus cable')
    doc.add_paragraph('(Optional) RS485-to-USB adapter for Modbus RTU')

    doc.add_heading('2.2 Software Requirements', 2)
    doc.add_paragraph('Windows 10/11 (x64)')
    doc.add_paragraph('.NET 9.0 Runtime (bundled, no separate installation needed)')

    doc.add_heading('2.3 Installation', 2)
    steps = ['Extract software package to any directory', 'Ensure ControlCAN.dll is in the same directory as the main program',
             'Double-click MotorTester.Wpf.exe to launch', 'Configuration file appsettings.yaml will be auto-generated on first run']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    # 3. Quick Start
    doc.add_page_break()
    doc.add_heading('3. Quick Start', 1)
    doc.add_heading('3.1 Connect Device', 2)
    steps = ['Insert ZLG USBCAN2 into USB port', 'Connect CAN bus to drive',
             'Select device index, channel, baud rate in software', 'Click "Connect" button',
             'Status bar shows "Connected" when successful']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    doc.add_heading('3.2 Discover Nodes', 2)
    doc.add_paragraph('After connection, software automatically listens for heartbeat frames (0x700+NodeID). Nodes appear in the node list when online. Click a node to switch to its workspace.')

    doc.add_heading('3.3 Enable Motor', 2)
    steps = ['Switch to "Motor Control" tab', 'Click "Enable" button',
             'Wait for state to become "Operation Enabled"', 'Select control mode (Velocity/Position/Torque)',
             'Set target value and start']
    for i, s in enumerate(steps, 1):
        doc.add_paragraph(f'{i}. {s}')

    # 4-6. CAN Bus, CANopen, Multi-Node
    doc.add_page_break()
    doc.add_heading('4. CAN Bus Communication', 1)
    doc.add_paragraph('Device Index: Usually 0 (select 1, 2... if multiple ZLG devices)')
    doc.add_paragraph('CAN Channel: CH0 or CH1')
    doc.add_paragraph('Baud Rate: 125K / 250K / 500K / 1000K')
    doc.add_paragraph('Status bar displays: Connection status, Rx/Tx frame count, dropped frames')
    doc.add_paragraph('Raw frame monitor: View all frames, filter by COB-ID, export to CSV')

    doc.add_page_break()
    doc.add_heading('5. CANopen Protocol', 1)
    doc.add_heading('5.1 NMT Network Management', 2)
    doc.add_paragraph('Commands: Start (0x01), Stop (0x02), Pre-Operational (0x80), Reset Node (0x81), Reset Communication (0x82)')

    doc.add_heading('5.2 SDO Service Data Object', 2)
    doc.add_paragraph('Read: Enter index, sub-index, click "Read"')
    doc.add_paragraph('Write: Enter index, sub-index, value, click "Write"')
    doc.add_paragraph('Timeout: 5 seconds (configurable in settings)')

    doc.add_heading('5.3 PDO Process Data Object', 2)
    doc.add_paragraph('TPDO (Transmit PDO): Drive → PC, real-time status data')
    doc.add_paragraph('RPDO (Receive PDO): PC → Drive, control commands')
    doc.add_paragraph('Default mapping: TPDO1-4 for velocity, position, current, temperature, etc.')

    doc.add_page_break()
    doc.add_heading('6. Multi-Node Management', 1)
    doc.add_paragraph('Automatic node discovery via heartbeat frames (0x700+NodeID)')
    doc.add_paragraph('Each node has independent workspace: Motor Control, Parameters, Trend Chart, Test Sequence, Power Cycle, PDO Config')
    doc.add_paragraph('Concurrency: Same node allows 1 write + 1 read task in parallel; different nodes run fully parallel')

    # 7-9. Motor Control, Parameters, Trend Chart
    doc.add_page_break()
    doc.add_heading('7. Motor Control', 1)
    doc.add_heading('7.1 Enable/Disable', 2)
    doc.add_paragraph('Enable: Execute CIA402 state machine (Fault Reset → Ready to Switch On → Switched On → Operation Enabled)')
    doc.add_paragraph('Disable: Send control word 0x80, stop immediately')

    doc.add_heading('7.2 Velocity Mode', 2)
    doc.add_paragraph('Parameters: Target velocity (rpm), acceleration/deceleration time (ms)')
    doc.add_paragraph('Velocity cycle: Forward time, reverse time, stop time, cycle count (0=infinite)')

    doc.add_heading('7.3 Position Mode', 2)
    doc.add_paragraph('Parameters: Position A/B (pulse), velocity (rpm), position window (pulse), cycle count')
    doc.add_paragraph('Target reached: |Actual Position - Target Position| ≤ Position Window')

    doc.add_heading('7.4 Torque Mode', 2)
    doc.add_paragraph('Parameters: Target torque (×0.1% rated), max velocity (rpm), acceleration time (ms)')

    doc.add_heading('7.5 JOG', 2)
    doc.add_paragraph('Press and hold forward/reverse button for continuous motion, release to stop immediately')

    doc.add_page_break()
    doc.add_heading('8. Parameter Management', 1)
    doc.add_paragraph('Display 73 object dictionary parameters: address, name, current value, range, default value')
    doc.add_paragraph('Batch read: Click "Upload All Parameters"')
    doc.add_paragraph('Single write: Edit cell and press Enter')
    doc.add_paragraph('Save to drive: Click "Save Parameters" (write 0x1010 sub01=0x73617665)')
    doc.add_paragraph('Export: Click "Export CSV"')

    doc.add_page_break()
    doc.add_heading('9. Real-time Data & Trend Chart', 1)
    doc.add_paragraph('Real-time display: Velocity, position, torque, current, voltage, temperature, status word, alarm code')
    doc.add_paragraph('9 channels: Velocity, position, torque, current, voltage, coil temp, module temp, 2nd encoder, user position')
    doc.add_paragraph('Sampling period: 10ms~1000ms, default 50ms')
    doc.add_paragraph('Display mode: Real-time (last 600 points) / Full history (downsampled)')
    doc.add_paragraph('Features: Auto-fit view, manual zoom/pan, export CSV')

    # 10-12. Test Sequence, Modbus, Power Cycle
    doc.add_page_break()
    doc.add_heading('10. Test Sequence (Endurance Test)', 1)
    doc.add_paragraph('Mode selection: Velocity / Position / Torque')
    doc.add_paragraph('Threshold monitoring (every 200ms): Current, torque, temperature, bus voltage min/max')
    doc.add_paragraph('Data logging: Check "Record Test Data" to auto-generate CSV in TestLogs/test_yyyyMMdd_HHmmss.csv')
    doc.add_paragraph('Config import/export: Save test configuration as JSON for reuse')

    doc.add_page_break()
    doc.add_heading('11. Modbus RTU Load Testing', 1)
    doc.add_paragraph('Serial port config: Port, baud rate (1200~115200), slave ID')
    doc.add_paragraph('Manual read/write: Read holding registers (FC03), write single register (FC06)')
    doc.add_paragraph('Load sequence: Load steps from CSV (Step,Register,Value,DurationS,Description)')
    doc.add_paragraph('Record registers: Input comma-separated addresses (supports 0x hex), read and log to CSV (column MB_0xXXXX)')

    doc.add_page_break()
    doc.add_heading('12. Power Cycle Test', 1)
    doc.add_paragraph('Automated power cycling via Modbus-controlled external relay')
    doc.add_paragraph('Config: Power-on/off register address and value, wait time, cycle count')
    doc.add_paragraph('Motion mode: Position or velocity mode, auto-enable and start after power-on')
    doc.add_paragraph('Data logging: Record motion data and power cycle timestamps')

    # 13-16. PDO Config, Config Files, Troubleshooting, Appendix
    doc.add_page_break()
    doc.add_heading('13. PDO Configuration', 1)
    doc.add_paragraph('Default config: Auto-load tpdo-mapping.json when node comes online')
    doc.add_paragraph('Custom config: Object index/sub-index, bit length (8/16/32), transmission type (async 0xFF / sync 0x01~0xF0), event timer (ms), inhibit time (×0.1ms)')
    doc.add_paragraph('Config flow: NMT Pre-Op → Write PDO mapping → NMT Start → Save parameters')
    doc.add_paragraph('Clear PDO: Disable all PDO channels and clear mappings')

    doc.add_page_break()
    doc.add_heading('14. Configuration Files', 1)
    doc.add_paragraph('appsettings.yaml: Main config (connection, protocol, mileage calculation, motor control defaults)')
    doc.add_paragraph('tpdo-mapping.json: TPDO default mapping, auto-loaded on node startup')
    doc.add_paragraph('parameters.csv: 73 object dictionary parameter definitions, directly editable')
    doc.add_paragraph('pdo_mappable_objects.csv: 56 mappable objects for PDO config UI')
    doc.add_paragraph('kilometer.csv: Mileage persistence, auto-saved on exit')

    doc.add_page_break()
    doc.add_heading('15. Troubleshooting', 1)
    doc.add_heading('15.1 Cannot Connect Device', 2)
    doc.add_paragraph('• Check ZLG USBCAN2 is plugged in')
    doc.add_paragraph('• Verify device index is correct (usually 0)')
    doc.add_paragraph('• Ensure ControlCAN.dll exists')
    doc.add_paragraph('• Try different USB port')

    doc.add_heading('15.2 Node Not Online', 2)
    doc.add_paragraph('• Check CAN bus connection')
    doc.add_paragraph('• Verify baud rate matches drive')
    doc.add_paragraph('• Check if drive sends heartbeat (0x700+NodeID)')
    doc.add_paragraph('• View raw frame monitor for data')

    doc.add_heading('15.3 SDO Timeout', 2)
    doc.add_paragraph('• Check node is online')
    doc.add_paragraph('• Verify object index is correct')
    doc.add_paragraph('• Increase SDO timeout (settings page)')
    doc.add_paragraph('• Check error code description')

    doc.add_page_break()
    doc.add_heading('16. Appendix', 1)
    doc.add_heading('16.1 Alarm Codes (Partial)', 2)
    alarms = [
        ('0x0003', 'Under voltage'),
        ('0x0004', 'Over voltage'),
        ('0x0006', 'Over current'),
        ('0x0008', 'Velocity deviation'),
        ('0x0009', 'Position deviation'),
        ('0x0017', 'Drive overload'),
        ('0x0018', 'Motor overload'),
        ('0x0019', 'Coil temperature alarm'),
        ('0x0020', 'Module temperature alarm'),
        ('0x0030', 'Serial communication fault'),
        ('0x0310', 'CANopen sync timeout')
    ]
    for code, desc in alarms:
        doc.add_paragraph(f'{code}: {desc}')

    doc.add_heading('16.2 Common Object Dictionary Addresses', 2)
    objects = [
        ('0x6040', 'Control word'),
        ('0x6041', 'Status word'),
        ('0x6060', 'Modes of operation'),
        ('0x6061', 'Modes of operation display'),
        ('0x6064', 'Position actual value'),
        ('0x60FF', 'Target velocity'),
        ('0x607A', 'Target position'),
        ('0x6071', 'Target torque'),
        ('0x6087', 'Acceleration/deceleration time'),
        ('0x1010', 'Save parameters')
    ]
    for addr, name in objects:
        doc.add_paragraph(f'{addr}: {name}')

    doc.add_heading('16.3 Technical Support', 2)
    doc.add_paragraph('For detailed documentation, see docs directory:')
    doc.add_paragraph('• requirements.md - Complete feature requirements')
    doc.add_paragraph('• development-plan.md - Architecture design')

    doc.save('说明书/MotorTester_UserManual_EN.docx')
    print('英文手册完成')

if __name__ == '__main__':
    create_cn_manual()
    create_en_manual()
