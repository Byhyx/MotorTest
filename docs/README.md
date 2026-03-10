# 电机测试软件 - 项目概览

**项目名称**：CANopen 电机测试软件
**技术栈**：.NET 9.0 + WPF + MVVM
**协议标准**：CANopen CIA301 / CIA402
**硬件接口**：ZLG USBCAN2
**最后更新**：2026-03-10

---

## 项目简介

基于 CANopen 协议的伺服电机测试软件，支持多节点并发控制、实时数据采集、耐久测试、上下电测试等功能。采用清晰的分层架构和 MVVM 模式，易于维护和扩展。

---

## 核心功能

### 1. CAN 总线通信
- ZLG USBCAN2 设备管理（打开/关闭/状态监控）
- 波特率配置：125K / 250K / 500K / 1000K
- 三线程架构：接收线程 + 分发线程 + 发送线程
- 原始帧监控与CSV实时保存
- 总线负载率显示

### 2. CANopen 协议支持
- **NMT 服务**：节点状态管理（Start/Stop/PreOperational/Reset）
- **SDO 服务**：对象字典读写（支持超时重试）
- **PDO 服务**：TPDO1-4 接收 + RPDO1-4 发送
- **心跳监控**：自动检测节点在线/离线状态（可配置超时）
- **PDO 配置**：可视化配置 TPDO/RPDO 映射（56个可映射对象）

### 3. CIA402 电机控制
- **状态机控制**：使能/去使能/故障复位/快速停止
- **多种运行模式**：
  - 速度模式（正反转循环、JOG点动）
  - 位置模式（往复运动、到位检测）
  - 力矩模式（恒转矩控制）
  - 回零模式（堵转回零/记录当前位置）
- **实时数据监控**：速度/位置/转矩/电流/电压/温度/报警码
- **固件版本读取**：自动等待 PreOperational 状态后读取

### 4. 多节点管理
- 节点工作区（主Tab + 子Tab结构）
- 节点在线状态显示（离线标记）
- 写读分离并发仲裁（1写+1读并行，写写互斥）
- 诊断主控抢占停止（节点级/全局急停）

### 5. 参数管理
- 73个对象字典参数（CSV驱动）
- 批量读取/写入（进度显示）
- 导出CSV / 导入EDS文件

### 6. 数据采集与趋势图
- 9通道实时趋势图（OxyPlot）
- 双Y轴显示（速度/位置/转矩 左轴，电流/电压/温度 右轴）
- 采集周期可调（10~1000ms）
- 里程统计（累计行驶距离）
- 自适应视角 + 手动缩放/平移

### 7. 耐久测试
- **三种测试模式**：速度/位置/力矩
- **阈值监测**：电流/转矩/温度上限，母线电压上下限
- **数据记录**：CSV格式，全程记录
- **Modbus 带载测试**：支持负载序列（10步可配置）
- **配置导入/导出**：JSON格式

### 8. 上下电测试
- Modbus RTU 控制电源开关
- 自动循环：断电→等待→上电→使能→运行→下使能→快照
- TPDO 字段记录（可选记录/差值计算）
- 差值弹框显示

### 9. 配置管理
- 所有默认值从 `appsettings.json` 读取
- 连接参数/协议参数/电机控制参数/测试参数统一管理
- 支持运行时修改（重启生效）

---

## 项目结构

```
MotorTester/
├── src/
│   ├── MotorTester.Core/              # 核心业务逻辑（纯.NET）
│   │   ├── Abstractions/              # 接口定义
│   │   ├── Models/                    # 数据模型
│   │   ├── Protocols/                 # 协议类型定义
│   │   ├── Settings/                  # 配置管理
│   │   ├── Mileage/                   # 里程计算
│   │   ├── Parameters/                # 参数管理
│   │   ├── TestSequence/              # 测试序列引擎
│   │   └── PowerCycle/                # 上下电测试引擎
│   ├── MotorTester.Infrastructure/    # 基础设施层（硬件交互）
│   │   ├── CanOpen/                   # CANopen 协议实现
│   │   ├── Zlg/                       # ZLG 硬件驱动
│   │   └── Modbus/                    # Modbus RTU 实现
│   └── MotorTester.Wpf/               # WPF 表示层
│       ├── ViewModels/                # MVVM ViewModels
│       ├── Views/                     # XAML 视图
│       ├── Converters/                # 值转换器
│       ├── Themes/                    # 主题样式
│       └── Concurrency/               # 并发控制
├── tests/
│   └── MotorTester.Core.Tests/        # 单元测试
├── docs/                              # 文档
│   ├── README.md                      # 项目概览（本文件）
│   ├── requirements.md                # 详细需求文档
│   ├── development-plan.md            # 开发计划
│   └── 项目开发进度.md                 # 进度跟踪
└── MotorTester.slnx                   # 解决方案文件

```

---

## 技术亮点

1. **清晰的分层架构**：Core（业务）→ Infrastructure（硬件）→ Wpf（UI）
2. **MVVM 模式**：ViewModels 零 WPF 依赖，易于测试
3. **依赖注入**：所有服务通过 DI 容器管理
4. **并发控制**：NodeCommandBroker 实现写读分离仲裁
5. **配置驱动**：参数定义、PDO映射、负载序列均由 CSV 驱动
6. **性能优化**：图表预分配缓冲区、零分配快照、异步渲染
7. **工业化 UI**：IndustrialFlat 主题，卡片化布局，语义化配色

---

## 快速开始

### 构建项目
```bash
dotnet build
```

### 运行程序
```bash
dotnet run --project src/MotorTester.Wpf
```

### 运行测试
```bash
dotnet test tests/MotorTester.Core.Tests
```

### 发布单文件
```bash
dotnet publish src/MotorTester.Wpf -c Release -r win-x64 --self-contained
```

---

## 配置文件

### appsettings.json
所有默认值配置，包括：
- 连接参数（设备索引/通道/波特率）
- 协议参数（SDO超时/心跳超时/默认节点ID）
- 电机控制参数（速度/位置/力矩/回零参数）
- 测试序列参数（阈值/循环次数/采集间隔）
- 上下电测试参数（Modbus连接/断电上电指令）

### parameters.csv
73个对象字典参数定义（索引/名称/类型/范围/默认值）

### pdo_mappable_objects.csv
56个可映射对象定义（索引/名称/类型/映射属性）

### load_sequence.csv
Modbus 负载序列（10步：空载→轻载→中载→满载→降载→空载）

---

## 文档索引

- **需求文档**：`docs/requirements.md` - 详细功能需求和对象字典
- **开发计划**：`docs/development-plan.md` - 架构设计和实现计划
- **进度跟踪**：`docs/项目开发进度.md` - 各阶段完成情况
- **电机手册**：`docs/电机使用说明书.pdf` - 硬件参考文档

---

## 许可证

本项目为内部工具，未开源。
