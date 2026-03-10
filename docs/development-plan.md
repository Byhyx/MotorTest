# 电机测试软件开发计划

**项目**：CANopen 电机测试软件（.NET 9.0 + WPF）
**最后更新**：2026-03-10
**当前状态**：阶段十三已完成，核心功能全部实现

---

## 项目架构

## 项目架构

### 分层设计

```
┌─────────────────────────────────────────┐
│   MotorTester.Wpf (表示层)              │
│   - ViewModels (MVVM)                   │
│   - Views (XAML)                        │
│   - Converters / Themes                 │
└─────────────────┬───────────────────────┘
                  │ 依赖
┌─────────────────▼───────────────────────┐
│   MotorTester.Core (业务层)             │
│   - Abstractions (接口)                 │
│   - Protocols (协议类型)                │
│   - Settings / Parameters / Mileage    │
│   - TestSequence / PowerCycle          │
└─────────────────┬───────────────────────┘
                  │ 依赖
┌─────────────────▼───────────────────────┐
│   MotorTester.Infrastructure (基础设施) │
│   - CanOpen (协议实现)                  │
│   - Zlg (硬件驱动)                      │
│   - Modbus (RTU实现)                    │
└─────────────────────────────────────────┘
```

### 核心模式

- **MVVM**：ViewModels 零 WPF 依赖，使用 CommunityToolkit.Mvvm
- **依赖注入**：所有服务通过 ServiceCollection 管理
- **事件驱动**：CAN 帧接收、状态变化、数据更新均通过事件
- **并发控制**：NodeCommandBroker 实现写读分离仲裁
- **配置驱动**：参数定义、PDO映射、负载序列由 CSV 驱动

---

## 已完成阶段总览

| 阶段 | 名称 | 核心内容 | 状态 |
|------|------|----------|------|
| 一 | 基础框架 + CAN通信 | ZlgCanBus三线程架构、原始帧监控 | ✅ |
| 二 | CANopen协议层 | NMT/SDO/PDO服务、路由器 | ✅ |
| 三 | CIA402电机控制 | 状态机、多模式运行、TPDO解析 | ✅ |
| 四 | 参数管理 | 73参数CSV驱动、批量读写、EDS导入 | ✅ |
| 五 | 趋势图表 | 9通道OxyPlot、里程统计、性能优化 | ✅ |
| 六 | 多节点管理 | 节点工作区、并发仲裁、停止链路 | ✅ |
| 七 | Modbus带载测试 | ModbusRTU实现、负载序列 | ✅ |
| 八 | UI重设计 | IndustrialFlat主题、卡片化布局 | ✅ |
| 九 | 集成测试 | 待完善 | ⏳ |
| 十 | 上下电测试 | 电源控制、TPDO快照、差值计算 | ✅ |
| 十一 | UI优化中文化 | 按钮中文化、CSV保存、布局优化 | ✅ |
| 十二 | PDO配置功能 | TPDO/RPDO可视化配置、56对象 | ✅ |
| 十三 | 配置管理优化 | appsettings统一管理、节点状态 | ✅ |

---

## 阶段一：基础框架 + CAN通信层 ✅

### 目标
建立项目骨架，完成 ZLG 底层封装和收发队列架构，能收发原始 CAN 帧并在 UI 显示。

### 交付内容

**Infrastructure 层（ZLG 封装）**

`ZlgNative.cs` — 全部 P/Invoke 声明，`internal static`，禁止外部直接调用：
```csharp
// 仅列出需要的函数，不多封装
VCI_OpenDevice / VCI_CloseDevice / VCI_InitCAN
VCI_StartCAN   / VCI_ClearBuffer / VCI_ConnectDevice
VCI_Transmit   / VCI_Receive
```

`ZlgStructs.cs` — unsafe 结构体（VCI_CAN_OBJ、VCI_INIT_CONFIG、VCI_BOARD_INFO），集中在此，其余层不引用。

`ZlgCanBus.cs` — `ICanBus` 的唯一实现，内含完整的收发队列架构：
```
接收线程（AboveNormal）
  └─ 批量 VCI_Receive（每次最多 2000 帧，WaitTime=5ms）
  └─ 写入 RxChannel<CanFrame>（有界，容量 8000，写满丢弃并计数）

分发线程（Normal）
  └─ 从 RxChannel 读取
  └─ 触发 ICanBus.FrameReceived 事件（订阅者自行过滤 COB-ID）

发送线程（Normal）
  └─ 从 TxChannel<CanFrame> 读取（无界）
  └─ 串行调用 VCI_Transmit（避免多线程竞态）
  └─ 失败时触发 SendError 事件
```

**Core 层**

`ICanBus.cs`：
```csharp
public interface ICanBus
{
    Task OpenAsync(CanBusConfig config);
    void Close();
    void Send(CanFrame frame);                        // 入队，非阻塞
    event Action<CanFrame> FrameReceived;             // 分发线程触发
    event Action<CanBusStatus> StatusChanged;
    CanBusStats GetStats();                           // Rx/Tx/丢帧计数
}
```

`CanFrame.cs`（readonly record struct，零分配）：
```csharp
public readonly record struct CanFrame(
    uint Id, byte[] Data, bool IsExtended = false, bool IsRemote = false);
```

`CanBusConfig.cs`：设备索引、通道、波特率枚举（由 `AppSettings.Connection` 填充）。

**配置系统（与阶段一同步交付）**
- `AppSettings.cs` / 各子 Settings POCO
- `ISettingsService` / `JsonSettingsService`：启动加载，文件不存在写默认值
- `tpdo-mapping.json` 默认文件随程序一起发布（`CopyToOutputDirectory`）

**WPF 层**
- `MainWindow`：菜单栏 + 状态栏 + 内容区域骨架
- `ConnectionViewModel`：从 `ISettingsService.Current.Connection` 初始化，连接成功后调用 `SaveAsync()`
- `ConnectionView`：连接配置面板
- `RawFrameMonitorViewModel`（订阅 `FrameReceived`，UI 线程限流刷新，最多显示 2000 条）
- `RawFrameMonitorView` 已合并至 `CanOpenDiagView` 下半区域，不再作为独立 Tab
- 原始帧监控含开始/停止捕获控制，连接后不自动捕获

**NuGet 引用**
- CommunityToolkit.Mvvm
- Microsoft.Extensions.DependencyInjection

### 阶段一测试 UI

```
┌─────────────────────────────────────────────────────┐
│  [设备索引▼] [通道▼] [波特率▼] [连接] [断开]          │
│  状态: ● 已连接 500K CH0  丢帧: 0                    │
├─────────────────────────────────────────────────────┤
│  序号 │ 时间戳       │ 方向 │ 帧ID  │ 数据            │
│  001  │ 00:00:01.234 │ RX   │ 0x701 │ 05              │
│  002  │ 00:00:01.250 │ TX   │ 0x000 │ 01 01           │
├─────────────────────────────────────────────────────┤
│  帧ID:[    ] 数据:[                    ] [发送]       │
│  Rx:1234  Tx:56  Tx_Err:0  RxDrop:0   [清空]        │
└─────────────────────────────────────────────────────┘
```

### 完成目标
- [ ] 能打开/关闭 ZLG USBCAN2 设备
- [ ] 接收线程批量拉帧写入 RxChannel，UI 不卡顿
- [ ] 发送帧入 TxChannel，发送线程串行写出，无竞态
- [ ] 状态栏实时显示 Rx/Tx/丢帧计数
- [ ] `FakeCanBus` 可在无硬件时驱动 UI 测试

---

## 阶段二：CANopen CIA301 协议层

### 目标
实现 NMT、SDO、心跳监控，能自动发现节点并完成 TPDO 配置；支持默认和自定义两种 PDO 配置模式。

### 交付内容

**Core 层**
- `CanOpenMessageRouter`：订阅 `ICanBus.FrameReceived`，按 COB-ID 范围路由（注册式）
- `NmtService`：发送 NMT 命令、解析心跳帧，触发 `NodeStateChanged` 事件（不操作 UI）
- `SdoClient`：管理 127 个 `SdoSession`，提供 `ReadAsync` / `WriteAsync`（async/await，无忙等）
  - `SdoSession` 含 `SemaphoreSlim(1,1)`：同节点串行，跨节点并行
- `SdoErrorDecoder`：纯静态函数，错误码 → 中文字符串
- `TpdoConfigurator`：接收 `TpdoMappingConfig`，顺序 await SDO 写入，完成后触发 `Configured` 事件
  - 默认模式：节点进入 Operational 后自动加载 `tpdo-mapping.json` 并执行
  - 自定义模式：使用 UI 传入的 `TpdoMappingConfig` 执行，不自动触发
- `NodeManager`：用 `PeriodicTimer`（非 UI 定时器）检测心跳超时，触发 `NodeOnline` / `NodeOffline`

**ViewModel 层**（不引用 WPF，不引用 ICanBus）
- `NodeListViewModel`：订阅 `NodeManager.NodeOnline/NodeOffline`，维护 `ObservableCollection<NodeItem>`
- `DiagLogViewModel`：订阅 `NodeManager` 和 `SdoClient` 事件，维护日志 `ObservableCollection<string>`
- `PdoConfigViewModel`：
  - 持有 `ObservableCollection<PdoChannelConfig>`（4个通道，每通道含映射列表）
  - 启动时从 `ISettingsService.LoadTpdoMapping()` 加载初始值
  - `ApplyCommand`：调用 `TpdoConfigurator` 对当前选中节点下发配置
  - `SaveCommand`：调用 `ISettingsService.SaveTpdoMappingAsync()` 覆盖写回 `tpdo-mapping.json`
  - `SaveToEepromCommand`：SDO 写 `0x1010/sub01 = 0x73617665`
  - `ClearAllCommand`：对所有通道写 COB-ID bit31=1，再写映射条目数=0

**View 层**（code-behind 为空）
- `NodeListView`：DataGrid 绑定 `NodeListViewModel.Nodes`
- `DiagLogView`：ListBox 绑定 `DiagLogViewModel.Logs`，通过 Behavior 自动滚动
- `PdoConfigView`：PDO 配置面板（见下方测试 UI）

### 阶段二测试 UI

```
┌──────────────────┬──────────────────────────────────┐
│  在线节点         │  调试日志                         │
│  ID │ NMT状态    │  10:00:01 1# 电机上线              │
│  1  │ Operational│  10:00:02 1# TPDO配置中(默认)      │
│  2  │ pre-Op     │  10:00:03 1# TPDO配置完成          │
│  [NMT Start]     │  10:00:10 2# 电机上线              │
│  [NMT Stop]      │                                   │
│  [NMT Reset]     │                                   │
└──────────────────┴──────────────────────────────────┘
│  SDO 测试: 节点[1] 索引[0x300B] 子索引[0x00]         │
│  [读取] 值:________  [写入值:____] [写入]             │
├──────────────────────────────────────────────────────┤
│  PDO 配置  节点:[1▼]  模式: ● 默认  ○ 自定义          │
│  通道: [TPDO1▼]                                      │
│  传输类型:[255=异步▼]  事件周期:[50]ms                │
│  禁止时间:[0] ×0.1ms   同步计数:[0]                   │
│  ┌────────┬──────────┬──────────┐                    │
│  │ 对象索引│ 子索引   │ 位长度   │                    │
│  │ 0x3000 │ 0x00     │ 16       │                    │
│  │ 0x3001 │ 0x00     │ 32       │                    │
│  │ 0x3004 │ 0x00     │ 16       │                    │
│  └────────┴──────────┴──────────┘                    │
│  [+ 添加行] [- 删除行]                                │
│  [下发配置] [保存到文件] [固化EEPROM] [清空PDO]        │
└──────────────────────────────────────────────────────┘
```

### 完成目标
- [ ] 节点上线后自动出现在列表，下线后自动移除
- [ ] 默认模式：节点进入 Operational 后自动完成 TPDO 配置
- [ ] 自定义模式：UI 可编辑映射条目、传输类型、事件周期、禁止时间、同步计数
- [ ] 下发配置、固化 EEPROM、清空 PDO 按钮功能正常
- [ ] 自定义配置可保存到 tpdo-mapping.json，重启后自动加载
- [ ] SDO 读写功能正常，超时有错误提示
- [ ] 调试日志实时显示所有事件

---

## 阶段三：CIA402 电机控制 + 实时数据显示

### 目标
实现电机状态机控制，支持速度/位置/力矩三种模式，实时显示 TPDO 数据。

### 交付内容

**Core 层**
- `Cia402Controller`：状态机逻辑，不持有任何 UI 引用
  - `Task EnableAsync(byte nodeId, Cia402Mode mode)`
  - `Task SetSpeedAsync(byte nodeId, int rpm)`
  - `Task SetTorqueAsync(byte nodeId, short torque01Pct, int maxRpm, int accelMs)` — 写 0x6071/0x201A/0x6087
  - `Task SetPositionAsync(byte nodeId, int targetPulse)` — 写 0x607A + 控制字 bit4 触发
  - 状态变化通过 `event Action<Cia402State> StateChanged` 通知
- `PositionCycleEngine`：位置来回运动状态机（Core 层，`PeriodicTimer` 驱动）
  - 到位判断：`|actualPos - targetPos| ≤ positionWindow`，即实际位置落在 `[target - window, target + window]` 范围内视为到位（不依赖状态字 bit10，避免驱动器响应延迟）
  - 到位后切换方向，调用 `SetPositionAsync` 发下一个位置指令
  - `LoopCount = 0` 无限循环；`> 0` 完成后触发 `Completed` 事件并停止
- `TpdoParser`：纯数据解析，输入 `CanFrame`，输出 `MotorStatus`
- `MotorStatus`（readonly record）：Speed、AbsPosition、Torque、Current、Voltage、NTC1、NTC2、StatusWord、RunMode、UserPosition、AlarmCode
- `AlarmDecoder`：`static string Decode(ushort code)` — 37条报警码映射

**ViewModel 层**
- `MotorStatusViewModel`：订阅 `TpdoParser.StatusUpdated`，映射为 `[ObservableProperty]`
- `MotorControlViewModel`：
  - `[ObservableProperty] Cia402Mode SelectedMode` — 切换时写 0x6060
  - 速度模式：`TargetSpeed`、`SetSpeedCommand`
  - 位置模式：`PositionA`、`PositionB`、`PositionWindow`（到位误差，pulse）、`LoopCount`、`StartPositionCycleCommand`、`StopPositionCycleCommand`
  - 力矩模式：`TargetTorque`（0.1%）、`MaxSpeedRpm`、`AccelMs`、`SetTorqueCommand`

**View 层**（纯绑定）
- `MotorStatusView`：Label 绑定 ViewModel 属性
- `MotorControlView`：模式 TabControl，各模式独立参数面板

### 阶段三测试 UI

```
┌─────────────────────────────────────────────────────┐
│  当前节点: [1▼]   [使能]  [去使能]  [清故障]          │
├──────────────────┬──────────────────────────────────┤
│  实时状态         │  模式: ● 速度  ○ 位置  ○ 力矩     │
│  速度:  1000 rpm │  ─── 速度模式 ───────────────────│
│  位置: 12345 p   │  目标速度: [1000] rpm    [设置]   │
│  转矩:    35 %   │                                   │
│  电流:   3.8 A   │  ─── 位置模式 ───────────────────│
│  母线电压: 48 V  │  位置A: [10000] p  位置B: [-10000]│
│  线圈温度: 45°C  │  到位误差: [50] p  循环: [0=∞]    │
│  模块温度: 38°C  │  [开始往复]        [停止]          │
│  报警: ——        │                                   │
│  状态字: 0x0037  │  ─── 力矩模式 ───────────────────│
│  模式: 速度模式   │  目标转矩: [500] ×0.1%            │
│  用户位置: 12345 │  最大速度: [1000] rpm             │
│                  │  加减速时间: [200] ms   [设置]     │
└──────────────────┴──────────────────────────────────┘
```

### 完成目标
- [ ] 使能/去使能/清故障操作正常
- [ ] 速度模式：设置目标速度后电机按指定速度运行
- [ ] 位置模式：电机在位置A/B之间来回运动，到位后再发下一指令
- [ ] 位置模式：循环次数为0时无限循环，>0时完成后自动停止
- [ ] 力矩模式：设置目标转矩、最大速度、加减速时间后生效
- [ ] TPDO 数据实时刷新（50ms 周期）
- [ ] 报警发生时显示中文描述

---

## 阶段四：参数管理

### 目标
实现对象字典参数的读取、显示、在线修改，支持 EDS 文件导入扩展参数表。

### 交付内容

**Core 层**
- `ParameterDefinition`（参数定义：地址、子索引、名称、生效方式、权限、数据类型、范围、默认值）
- `ParameterRegistry`（从 `parameters.csv` 加载参数定义；EDS 导入后可替换）
- `CsvParameterParser`：解析 `parameters.csv`，文件不存在或格式错误时抛出异常
- `ParameterService`（批量读取、单条写入，基于 SdoClient）
- `EdsParser`：解析标准 EDS 文件（INI 格式），提取 `[IndexXXXX]` / `[XXXXsubY]` 条目，输出 `IReadOnlyList<ParameterDefinition>`
  - 支持字段：ParameterName、DataType、AccessType、DefaultValue、LowLimit、HighLimit

**工具**
- `tools/generate_parameters_csv.py`：Python 脚本，一次性生成默认 `parameters.csv`，内含 73 条参数定义

**WPF 层**
- `ParameterViewModel`（参数列表，支持编辑当前值列）
- `ParameterView`（DataGrid：地址/名称/当前值/生效方式/权限/范围/默认值）
  - 编辑单元格后触发 SDO 写入
  - Upload 按钮触发批量 SDO 读取
  - `ImportEdsCommand`：打开文件对话框选择 `.eds`，调用 `EdsParser`，刷新参数表
- `App.xaml.cs`：启动时加载 `parameters.csv`，失败则弹错误提示并退出

### 阶段四测试 UI

```
┌─────────────────────────────────────────────────────┐
│  节点: [1▼]  [读取全部参数]  [导出CSV]  [导入EDS]    │
├────────┬──────────────┬──────┬──────┬──────┬────────┤
│ 地址   │ 名称         │ 当前值│生效  │ 权限 │ 默认值 │
│ 0x2000 │ 密码         │ 123  │立即  │ R/W  │ 123    │
│ 0x2009 │ 额定转速     │ 1100 │上电  │ R/W  │ 1100   │
│ 0x2012 │ 速度比例增益 │ 240  │立即  │ R/W  │ 240    │
│ ...    │ ...          │ ...  │ ...  │ ...  │ ...    │
└────────┴──────────────┴──────┴──────┴──────┴────────┘
│  状态: 正在读取 45/73...  ████████░░░░  62%          │
└─────────────────────────────────────────────────────┘
```

### 完成目标
- [ ] 点击"读取全部参数"后参数逐一通过 SDO 读取并填入表格，进度条正常显示
- [ ] 双击当前值单元格可编辑，回车后立即 SDO 写入
- [ ] 导出 CSV 功能正常
- [ ] 导入 EDS 文件后参数表刷新为 EDS 中的条目（名称/类型/默认值等）

---

## 阶段五：趋势图表 + 里程统计

### 目标
实现实时趋势图（9条可选曲线）和里程累计统计。

### 交付内容

**Core 层**
- `TrendDataBuffer`（每个节点独立的时序数据缓冲，最大 100000 点，按通道名索引）
- `TrendChannel`（枚举：Speed、AbsPosition、Torque、Current、Voltage、NTC1、NTC2、Encoder2、UserPosition）
- `TrendSampler`：订阅 `TpdoParser.StatusUpdated`，按 `SampleIntervalMs` 节流写入 `TrendDataBuffer`
  - 内部用 `PeriodicTimer` 驱动，周期动态可调（10ms ~ 1000ms）
  - 修改周期时重建 `PeriodicTimer`，不丢失已有缓冲数据
- `MileageConfig`（轮径、减速比、编码器分辨率，从 AppSettings 读写）
- `MileageCalculator`（基于绝对位置脉冲计算里程，处理32位溢出）
- `MileageRepository`（CSV 读写，kilometer.csv）

**WPF 层**
- `TrendChartViewModel`：
  - `ObservableCollection<TrendChannelItem>` — 9条通道，每条含 `IsVisible`、`DisplayName`、`Unit`、`YAxisSide`
  - `[ObservableProperty] int SampleIntervalMs` — 范围 10~1000，默认 50，修改后写入 `AppSettings` 并通知 `TrendSampler`
  - 默认勾选：电流、母线电压、线圈温度、模块温度
  - 实时/全程模式切换
- `TrendChartView`：OxyPlot 双Y轴图表
  - 左Y轴：电流(A)、母线电压(V)、线圈温度(°C)、模块温度(°C)
  - 右Y轴：速度(rpm)、转矩(%)、绝对位置(pulse)、第二编码器位置、用户位置
  - 采集周期输入框（Slider 或 NumericUpDown，10~1000ms）
- `MileageViewModel`（各节点里程显示）
- `MileageSettingsViewModel`（轮径/减速比/编码器分辨率配置，保存到 appsettings.json）
- 节点列表增加里程列

### 阶段五测试 UI

```
┌─────────────────────────────────────────────────────┐
│  节点: [1▼]  [实时模式] [全程模式]  采集周期:[50]ms  │
│  左轴: ☑ 电流(A)  ☑ 母线电压(V)  ☑ 线圈温度  ☑ 模块温度  │
│  右轴: ☐ 速度(rpm)  ☐ 转矩(%)  ☐ 绝对位置  ☐ 编码器2  ☐ 用户位置 │
├─────────────────────────────────────────────────────┤
│  左^                                      ^右        │
│ 50│    ___电流___                         │1000      │
│   │   /          \                        │          │
│ 25│  /  ___温度___\___                    │ 500      │
│  0└──────────────────────────────> 时间   │0         │
│    10:00:00          10:05:00                        │
├─────────────────────────────────────────────────────┤
│  节点1 里程: 1234.567890 km  [清零]                  │
│  节点2 里程:  987.654321 km  [清零]                  │
├─────────────────────────────────────────────────────┤
│  里程计算参数                                         │
│  轮径(m):      [0.2  ]                               │
│  减速比:       [16   ]                               │
│  编码器分辨率: [32768]  pulse/rev    [保存]           │
└─────────────────────────────────────────────────────┘
```

### 完成目标
- [x] 实时模式显示最近 600 点，图表流畅滚动
- [x] 全程模式等比例抽样显示全部历史
- [x] 9条曲线均可独立勾选显示/隐藏，默认显示4条
- [x] 速度/位置/转矩走右Y轴，电流/温度/电压走左Y轴，通道名旁标注"←左轴"/"右轴→"
- [x] 采集周期输入框可在 10~1000ms 范围内修改，修改后立即生效
- [x] 里程随 TPDO1 数据实时累加，应用退出时自动保存到 CSV
- [x] 图表刷新与数据采集解耦（独立200ms定时器），消除卡顿
- [x] 自适应视角 ToggleButton，开启时坐标轴自动跟随数据范围
- [x] 每个可见通道实时显示最大值/最小值/平均值

---

## 阶段六：多节点管理 + 测试序列

### 目标
完善多节点切换，实现耐久测试自动循环序列。

### 交付内容

**Core 层**
- `TestSequenceEngine`（状态机：Idle→Running→Stopping→Waiting→Running）
- `TestConfig`（速度、启动时间、停止时间、循环次数）
- `TestDataRecorder`（测试过程数据记录到 CSV）

**WPF 层**
- `NodeListView` 增加：运行状态列、里程列、选中高亮
- `TestSequenceViewModel`（配置测试参数，启动/停止测试）
- `TestSequenceView`（测试配置面板 + 进度显示）

### 阶段六测试 UI

```
┌──────────────────┬──────────────────────────────────┐
│  在线节点         │  耐久测试配置                     │
│  ID│状态│里程(km)│  节点: [1▼]                       │
│  1 │使能│1234.56 │  目标速度: [1000] rpm             │
│  2 │就绪│ 987.65 │  启动时间: [5]  秒                │
│                  │  停止时间: [3]  秒                 │
│                  │  循环次数: [0=无限]                │
│                  │                                   │
│                  │  [开始测试]  [停止测试]             │
│                  │  状态: 运行中 第 123 次循环         │
│                  │  本次运行: 4.2s / 5.0s             │
└──────────────────┴──────────────────────────────────┘
```

### 完成目标
- [x] 测试序列自动循环：运行→停止→等待→运行
- [x] 测试数据实时写入 CSV 文件（records/test_yyyyMMdd_HHmmss.csv）
- [x] 停止测试后电机安全减速到零
- [x] 运行状态/进度/已完成循环数实时显示
- [x] 运行中禁止修改配置参数

---

## 阶段七：Modbus RTU 带载测试

### 目标
新增 Modbus RTU 带载测试功能，支持按 CSV 序列自动控制外部负载设备，与耐久测试联动。

### 交付内容

**Core 层**
- `IModbusClient` 接口 + `ModbusConfig`
- `ModbusRtuClient`：手写 RTU 帧，FC03/FC04/FC06/FC10，CRC16，SemaphoreSlim 串行化
- `LoadSequenceStep` 步骤模型 + `LoadSequenceParser` CSV 解析
- `TestSequenceEngine` 扩展：RunLoadSequenceAsync，按步骤写 Modbus + 等待 DurationS + 采集间隔读记录寄存器

**WPF 层**
- `ModbusViewModel` + `ModbusView`：串口连接、手动读写、序列文件加载、步骤预览
- `TestSequenceView` 集成 Modbus 带载序列 GroupBox

### 完成目标
- [x] Modbus RTU 连接/断开，FC03 读取，FC06 写入
- [x] 加载负载序列 CSV，步骤预览表格显示
- [x] 耐久测试中按步骤自动写 Modbus 寄存器
- [x] 采集间隔同步读取记录寄存器并写入 CSV

---

## 阶段八：UI 全面重设计

### 目标
将全部 View 重设计为扁平工业风浅色主题，统一视觉语言，提升操作体验，符合现代工控软件 UI 规范。

### 设计规范

**色彩体系**

| Token | 色值 | 用途 |
|-------|------|------|
| BgPage | `#F0F2F5` | 页面底色 |
| BgCard | `#FFFFFF` | 卡片/面板背景 |
| BgHeader | `#FAFBFC` | GroupBox 标题栏背景 |
| BgInput | `#FFFFFF` | 输入框背景 |
| BgInputDisabled | `#F5F6F8` | 禁用输入框背景 |
| BgStatusBar | `#1A2B45` | 状态栏深色背景 |
| AccentBlue | `#0066CC` | 主色调（工业蓝） |
| ColorSuccess | `#00A550` | 成功/运行（绿） |
| ColorDanger | `#E53935` | 危险/停止（红） |
| ColorWarning | `#F59E0B` | 警告/注意（橙） |
| BorderDefault | `#D0D5DD` | 默认边框 |
| BorderLight | `#E8ECF0` | 轻量边框/分隔线 |
| TextPrimary | `#1A1A2E` | 主文字 |
| TextSecondary | `#6B7280` | 次要文字/标签 |

**字体**
- UI 文字：`Microsoft YaHei UI`，12px
- 数值/代码：`Consolas`，12px
- 大数值显示：`Consolas Bold`，26px

**按钮语义**

| 样式 | 外观 | 用途 |
|------|------|------|
| BtnPrimary | 蓝色实心 | 主操作（连接、写入） |
| BtnSuccess | 绿色实心 | 启动/使能 |
| BtnDanger | 红色实心 | 停止/断开/危险 |
| BtnWarning | 橙色底白边 | 警告操作（回零、快停） |
| BtnSecondary | 白底蓝边 | 次要操作（导出、导入） |
| BtnGhost | 白底灰边 | 辅助操作（快捷读取） |

**GroupBox 卡片风格**
- 外层白色卡片，`1px #E8ECF0` 边框，`3px` 圆角
- 标题栏：`#FAFBFC` 背景，底部 `1px` 分隔线，左侧 `3px` 工业蓝竖条
- 内容区：`10px 8px` 内边距

**TabControl**
- Tab 条：白色背景，底部 `1px` 分隔线
- 选中 Tab：蓝色文字 + 底部 `2px` 蓝色指示线
- 未选中 Tab：灰色文字，hover 时浅蓝背景

**输入控件**
- 高度自适应（由 Padding 撑开，不设固定 Height），避免字体被裁剪
- TextBox Padding：`6,5`；Button Padding：`12,5`
- hover 时边框变蓝，focus 时 `1.5px` 蓝色边框

### 交付内容

| 文件 | 说明 |
|------|------|
| `Themes/IndustrialFlat.xaml` | 全局样式资源字典，定义所有控件样式和颜色 Token |
| `App.xaml` | MergedDictionaries 引入主题文件 |
| `MainWindow.xaml` | 顶部连接栏、Tab 样式、深色状态栏 |
| `ConnectionView.xaml` | 水平布局连接栏，语义化状态指示 |
| `MotorControlView.xaml` | 左列控制面板 + 右列 TPDO 实时数据卡片 |
| `TestSequenceView.xaml` | 左列节点/状态 + 右列可滚动配置面板 |
| `TrendChartView.xaml` | 工具栏卡片化，图表区带边框 |
| `ParameterView.xaml` | 工具栏卡片化，DataGrid 交替行色 |
| `ModbusView.xaml` | 左右分栏，顶部总开关 InfoBanner |
| `CanOpenDiagView.xaml` | 上半诊断 + 下半帧监控，工具栏卡片化 |

### 完成目标
- [x] 全局样式资源字典建立，所有控件样式统一管理
- [x] 所有 View 重设计为扁平工业风浅色主题
- [x] 按钮语义化分色，操作意图一目了然
- [x] GroupBox 替换为左侧蓝色竖条卡片风格
- [x] TabControl 底部指示线风格
- [x] 输入控件高度自适应，字体不被裁剪
- [x] 状态栏深色工业风，与页面形成对比
- [x] 所有功能绑定保持不变，零业务逻辑改动

---

## 阶段九：集成测试 + 完善

### 目标
整合所有功能，完善细节，修复集成问题，准备发布。

### 交付内容

- 应用配置持久化（上次连接参数、窗口大小）
- 错误处理完善（设备断线自动重连提示）
- 日志导出功能
- Self-contained 发布配置（x64，单文件）
- 用户手册（操作说明）

### 最终 UI 布局

```
┌─────────────────────────────────────────────────────────────────┐
│  [设备▼] [通道▼] [波特率▼]  [连接]  [断开]  ● 已连接 500K CH0  │  ← 白色顶栏
├─────────────────────────────────────────────────────────────────┤
│  CANopen诊断 │ 电机控制 │ 参数管理 │ 趋势图表 │ 耐久测试 │ Modbus│  ← Tab 底部蓝线
├─────────────────────────────────────────────────────────────────┤
│                                                                  │
│   ┌──────────────────┐   ┌──────────────────────────────────┐   │
│   │ ▌ 节点 / 状态    │   │ ▌ TPDO1 — 速度/位置/转矩        │   │
│   │  节点: 01        │   │  1234 rpm   56789 cnt   35 raw   │   │
│   │  状态: [绿] OP   │   └──────────────────────────────────┘   │
│   └──────────────────┘                                          │
│   ┌──────────────────┐   ┌──────────────────────────────────┐   │
│   │ ▌ 状态机控制     │   │ ▌ TPDO2 — 电流/电压/报警        │   │
│   │ [使能][去使能]   │   │  3.8 A    48 raw    OK           │   │
│   │ [快停][复位]     │   └──────────────────────────────────┘   │
│   └──────────────────┘                                          │
│                                                                  │
├─────────────────────────────────────────────────────────────────┤
│  ● 已连接  Rx 1234  Tx 56  Err 0  Drop 0        v1.2.3         │  ← 深色状态栏
└─────────────────────────────────────────────────────────────────┘
```

### 完成目标
- [ ] 所有阶段功能集成无冲突
- [ ] 连接参数在重启后自动恢复
- [ ] 设备断线有明确提示，重连后自动恢复
- [ ] 发布包可在无 .NET 运行时的机器上运行

---

## 配置文件系统

### 文件结构

```
MotorTester/
├── appsettings.json        # 用户配置（UI 可修改，自动保存）
├── tpdo-mapping.json       # TPDO 映射表（高级用户手动编辑）
└── kilometer.csv           # 里程持久化（运行时自动维护）
```

---

### appsettings.json — 用户配置

所有通过 UI 设置页修改的参数，统一写入此文件。

```json
{
  "Connection": {
    "DeviceIndex": 0,
    "Channel": 0,
    "BaudRate": "500K"
  },
  "Protocol": {
    "SdoTimeoutMs": 5000,
    "HeartbeatTimeoutMs": 3000
  },
  "Mileage": {
    "WheelDiameterM": 0.2,
    "GearRatio": 16,
    "EncoderResolution": 32768
  },
  "TestSequence": {
    "TargetSpeedRpm": 1000,
    "RunTimeS": 5,
    "StopTimeS": 3,
    "LoopCount": 0
  },
  "Ui": {
    "ChartMaxPoints": 600,
    "LogMaxLines": 10000,
    "ChartSampleIntervalMs": 50
  }
}
```

---

### tpdo-mapping.json — TPDO 映射配置

将原代码中硬编码的 40 条 SDO 配置外置为文件，高级用户可直接编辑调整映射；自定义模式下 UI 修改后也写回此文件。

字段说明：
- `TransmissionType`：0xFF = 异步（事件驱动），0x01~0xF0 = 同步（每 N 个 SYNC 帧发送一次）
- `EventTimerMs`：异步模式下的事件定时器周期（ms），0 = 禁用
- `InhibitTime`：禁止时间（单位 0.1ms），0 = 禁用
- `SyncStartValue`：同步模式下的同步计数起始值（1~240），仅 TransmissionType ≥ 1 时有效

```json
{
  "PdoChannels": [
    {
      "TxPdoIndex": "0x1800",
      "CobIdOffset": "0x180",
      "TransmissionType": 255,
      "EventTimerMs": 50,
      "InhibitTime": 0,
      "SyncStartValue": 0,
      "Mappings": [
        { "ObjectIndex": "0x3000", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x3001", "SubIndex": "0x00", "BitLength": 32 },
        { "ObjectIndex": "0x3004", "SubIndex": "0x00", "BitLength": 16 }
      ]
    },
    {
      "TxPdoIndex": "0x1801",
      "CobIdOffset": "0x280",
      "TransmissionType": 255,
      "EventTimerMs": 50,
      "InhibitTime": 0,
      "SyncStartValue": 0,
      "Mappings": [
        { "ObjectIndex": "0x3005", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x3009", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x300A", "SubIndex": "0x00", "BitLength": 32 }
      ]
    },
    {
      "TxPdoIndex": "0x1802",
      "CobIdOffset": "0x380",
      "TransmissionType": 255,
      "EventTimerMs": 50,
      "InhibitTime": 0,
      "SyncStartValue": 0,
      "Mappings": [
        { "ObjectIndex": "0x300D", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x300E", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x300F", "SubIndex": "0x00", "BitLength": 32 }
      ]
    },
    {
      "TxPdoIndex": "0x1803",
      "CobIdOffset": "0x480",
      "TransmissionType": 255,
      "EventTimerMs": 50,
      "InhibitTime": 0,
      "SyncStartValue": 0,
      "Mappings": [
        { "ObjectIndex": "0x6041", "SubIndex": "0x00", "BitLength": 16 },
        { "ObjectIndex": "0x6061", "SubIndex": "0x00", "BitLength": 8  },
        { "ObjectIndex": "0x6064", "SubIndex": "0x00", "BitLength": 32 }
      ]
    }
  ]
}
```

---

### Core 层实现

`AppSettings.cs` — 与 JSON 结构一一对应的 POCO：
```csharp
public class AppSettings
{
    public ConnectionSettings Connection { get; set; } = new();
    public ProtocolSettings    Protocol   { get; set; } = new();
    public MileageSettings     Mileage    { get; set; } = new();
    public TestSequenceSettings TestSequence { get; set; } = new();
    public UiSettings          Ui         { get; set; } = new();
}
```

`ISettingsService.cs`：
```csharp
public interface ISettingsService
{
    AppSettings Current { get; }
    Task SaveAsync();                                    // 写回 appsettings.json
    TpdoMappingConfig LoadTpdoMapping();                 // 读 tpdo-mapping.json
    Task SaveTpdoMappingAsync(TpdoMappingConfig config); // 自定义模式下覆盖写回
}
```

`JsonSettingsService.cs`：
- 启动时从 `appsettings.json` 反序列化，文件不存在则写入默认值
- `SaveAsync()` / `SaveTpdoMappingAsync()` 均使用原子替换（先写 `.tmp` 再 `File.Move(..., overwrite: true)`）
- 默认模式下 `tpdo-mapping.json` 只读；自定义模式保存时调用 `SaveTpdoMappingAsync`

---

### 配置加载时机

| 配置项 | 加载时机 | 保存时机 |
|--------|----------|----------|
| Connection | 应用启动 | 点击"连接"时 |
| Protocol | 应用启动 | 设置页保存时 |
| Mileage | 应用启动 | 设置页保存时 |
| TestSequence | 应用启动 | 点击"开始测试"时 |
| Ui | 应用启动 | 设置页保存时 |
| tpdo-mapping | 节点首次进入 Operational | 不保存（只读） |



| 用途 | 选型 | 替代原方案 |
|------|------|-----------|
| UI 框架 | WPF (.NET 9.0) | WinForms |
| MVVM | CommunityToolkit.Mvvm | 无 |
| 图表 | OxyPlot.Wpf | WinForms Chart |
| CSV | CsvHelper | 手写 / Office Interop |
| 配置 | System.Text.Json | 无 |
| DI 容器 | Microsoft.Extensions.DependencyInjection | 无 |
| 异步通道 | System.Threading.Channels | 自定义环形缓冲区 |
| 单元测试 | xUnit | 无 |

---

## 各阶段依赖关系

```
阶段一（CAN通信）
    └── 阶段二（CIA301协议）
            └── 阶段三（CIA402控制 + 实时数据）
                    ├── 阶段四（参数管理）
                    ├── 阶段五（图表 + 里程）
                    └── 阶段六（多节点 + 测试序列）
                                └── 阶段七（集成完善）
```

阶段四、五可并行开发（均依赖阶段三完成）。

---

## 阶段六补充：多节点并发重构（2026-03-03）

### 目标
在“多节点管理 + 测试序列”基础上，升级为节点工作区模型，并落地写读分离并发控制。

### 交付内容

1. 节点工作区
- 新增 `NodeWorkspace`：每个 NodeId 一套独立子Tab上下文。
- 主界面改为“诊断主控 + 节点主Tab（每节点内含功能子Tab）”。

2. 并发与仲裁
- 新增 `INodeExecutionPolicy`：同节点 `WriteLane=1`、`ReadLane=1`。
- 新增 `NodeCommandBroker`：统一写命令入口，提供占用冲突拦截。
- 冲突规则：同节点写写互斥；写读可并行；跨节点互不影响。

3. 主控能力
- 诊断页主控化：支持节点级停止、全局停止（急停优先级最高）。

4. 日志与可观测
- 日志字段补充：NodeId、来源功能页、TaskKind、结果。

### 阶段六补充验收
- [ ] 4~8节点同时在线，每节点Tab独立运行。
- [ ] 同节点可“1写+1读”，不可“写+写”。
- [ ] 跨节点并发互不干扰。
- [ ] 主控停止某节点任务后，仅目标节点受影响。

---

## 阶段九补充：并发回归与压测门槛（2026-03-03）

- [ ] 并发回归：覆盖同节点冲突拦截、跨节点独立并行。
- [ ] 30分钟稳定性压测：8节点并行场景无死锁、无UI卡死、无跨节点串扰。
- [ ] 主控操作审计：节点停止/全局停止链路可追溯。

## 阶段六补充执行进展（2026-03-03 更新）

### 已完成
1. 节点工作区骨架
- MainWindow 已改为“源数据帧诊断 + 节点工作区”双主域。
- 节点工作区已支持每节点主Tab，且每节点内包含 6 个子Tab（电机控制/参数管理/趋势图表/耐久测试/测功机设置/上下电测试）。

2. 并发仲裁基础设施
- 新增 `INodeExecutionPolicy`、`NodeExecutionPolicy`（同节点默认 1写+1读）。
- 新增 `INodeCommandBroker`、`NodeCommandBroker`（按 NodeId 维度仲裁）。

3. 业务写入口仲裁接入（进行中的核心部分）
- MotorControl：关键写命令及长周期任务已接入写仲裁。
- Parameter：批量读、单项写、保存 Flash 已接入仲裁。
- TestSequence：启动测试、控制写命令已接入仲裁，测试运行期持有写租约。
- PowerCycle：启动流程与手动上下电命令已接入仲裁，运行期持有写租约。

### 进行中
1. 构造链路收口
- NodeWorkspaceManager 仍需统一适配新增构造参数（broker 注入链路）。

2. 主控能力闭环
- 诊断主控“节点停止/全局停止”动作链路尚未落地到 WorkspaceManager。

3. 日志规范化
- NodeId/TaskKind/来源页/结果等统一日志字段尚未全量接入。

### 风险与阻塞
- `dotnet restore/build` 受 `NU1301` 影响，当前无法完成完整构建与回归验证。
- 该阻塞未解除前，阶段六补充仅能按“代码改造完成度”推进，验收门槛暂不关闭。

### 下一步（恢复开发时）
1. 完成 NodeWorkspaceManager 构造链路适配并做全量编译。
2. 补齐诊断主控停止链路（节点级/全局）。
3. 完成并发回归用例并更新阶段九压测记录。
