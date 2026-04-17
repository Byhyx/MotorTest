# MotorTester 性能优化设计（第2批 + 完整第3批）

- **日期**：2026-04-16
- **范围**：仅执行既定优化清单中的第2批与完整第3批
- **场景假设**：离线单机工业使用（不涉及联网攻击面扩展）
- **目标**：在不改变业务功能语义前提下，降低高频路径分配、降低UI线程压力、降低I/O放大与CPU空转

---

## 1. 总体架构与改造边界

本次改造仅做性能实现层优化，不新增业务功能、不改变操作流程、不调整协议语义。

### 1.1 覆盖模块

1. **CAN采集链路降分配**
   - `src/MotorTester.Core/Protocols/CanFrame.cs`
   - `src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`
2. **CAN路由链路去每帧分配**
   - `src/MotorTester.Infrastructure/CanOpen/CanOpenRouter.cs`
3. **UI刷新节流**
   - `src/MotorTester.Wpf/Views/CanOpenDiagView.xaml.cs`
   - `src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
   - `src/MotorTester.Wpf/WpfDispatcher.cs`
4. **原始帧CSV写入批处理**
   - `src/MotorTester.Wpf/ViewModels/RawFrameMonitorViewModel.cs`
5. **后台链路优化**
   - `src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`（SendLoop阻塞读）
   - `src/MotorTester.Infrastructure/CanOpen/SdoTelemetryService.cs`（快照降分配）

### 1.2 不在本次范围

- 安全加固第1批（DLL加载、固件签名、配置路径白名单）
- 业务规则变更（测试流程、报警策略、参数模型）
- UI布局与交互改版

---

## 2. 关键设计约束（已确认）

### 2.1 CAN长度语义必须保持

用户明确关注非8字节报文与PDO长度兼容。本次采取“固定8字节内联承载 + 显式DataLength”的设计，但**绝不改变总线DLC语义**。

必须满足：

- `0 <= DataLength <= 8`
- 发送仅使用 `DataLength` 前N字节
- 接收解析先校验 `DataLength` 再读取
- 非8字节报文（2/4/6等）行为与当前一致

依据：底层 `VCI_CAN_OBJ` 本身即固定8字节Data + `DataLen`（`src/MotorTester.Infrastructure/Zlg/ZlgStructs.cs`）。

### 2.2 行为一致性优先

所有改造以“性能实现替换”为目标，外部功能表现保持一致：

- 节点发现、NMT/SDO/PDO流程不变
- 日志显示内容不变（仅刷新频率可能更平滑）
- 原始帧保存格式不变

---

## 3. 组件级改造设计

### 3.1 CanFrame 内存模型重构（完整第3批核心）

**文件**：`src/MotorTester.Core/Protocols/CanFrame.cs`

#### 现状
- `CanFrame` 使用 `byte[] Data`
- 高频接收路径每帧分配数组，GC压力大

#### 目标设计
- 改为内联承载（8字节）+ `DataLength`
- 提供高频读取API（按索引取字节、复制有效区间）
- 保留低频兼容入口（必要时导出 `byte[]`）

#### 兼容原则
- 对外调用侧尽量少改，重点改高频消费点
- 所有长度判断迁移为 `DataLength` 语义

---

### 3.2 ZlgCanBus 接收/发送环路优化

**文件**：`src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`

#### 接收环（`ReceiveLoop`）
- 当前：每帧 `new byte[len]` + 拷贝
- 改造：直接构造内联 `CanFrame`，避免数组分配

#### 发送环（`SendLoop`）
- 当前：`TryRead + Thread.Sleep(1)` 空转
- 改造：阻塞读取（`ReadAsync` / `WaitToReadAsync`）

#### 预期收益
- 降低CPU空转占用
- 降低高帧率下GC频率

---

### 3.3 CanOpenRouter 去每帧快照分配

**文件**：`src/MotorTester.Infrastructure/CanOpen/CanOpenRouter.cs`

#### 当前问题
- `Dispatch` 每帧执行 `snapshot = [.. _subscriptions]`

#### 改造策略
- 订阅/退订时维护copy-on-write快照
- 分发时直接遍历当前快照

#### 并发语义
- 保持线程安全
- 保持分发顺序与当前实现一致

---

### 3.4 RawFrame CSV 批量写

**文件**：`src/MotorTester.Wpf/ViewModels/RawFrameMonitorViewModel.cs`

#### 当前问题
- 每帧 `WriteLine` 后 `Flush()`（高I/O放大）

#### 改造策略
- 行数阈值 + 时间阈值双触发flush（示例：200行或500ms）
- 停止保存/关闭时强制flush
- 异常时不阻断采集主流程

---

### 3.5 UI刷新节流（第2批核心）

#### A. 原始帧视图刷新
- **文件**：`src/MotorTester.Wpf/Views/CanOpenDiagView.xaml.cs`
- 策略：`Flush` 保持高频，`ScrollIntoView` 分频（150~200ms）

#### B. 趋势图刷新
- **文件**：`src/MotorTester.Wpf/ViewModels/FrameTrendViewModel.cs`
- 策略：采样入缓冲，定时批量入图，限频 `InvalidatePlot`

#### C. Dispatcher高频路径
- **文件**：`src/MotorTester.Wpf/WpfDispatcher.cs`
- 策略：高频路径优先 `InvokeAsync`，减少同步 `Invoke` 阻塞

---

### 3.6 SDO快照降分配

**文件**：`src/MotorTester.Infrastructure/CanOpen/SdoTelemetryService.cs`

#### 当前问题
- `PollAddressGroupAsync` 与 `PublishSnapshot` 中重复 `Clone()` 与字典重建

#### 改造策略
- 仅值变化时更新字段缓存
- 减少不必要的 `byte[]` 克隆
- 控制发布快照时临时对象数量
- 对外接口 `ISdoSnapshotStore` 语义不变

---

## 4. 改造后数据流与并发行为

### 4.1 接收链路
`VCI_Receive -> 内联CanFrame(DataLength) -> RxChannel -> DispatchLoop -> Router订阅者`

- 通道容量、丢弃策略保持不变
- 回调异常处理策略保持不变

### 4.2 发送链路
`业务Send -> TxChannel -> 阻塞SendLoop -> VCI_Transmit`

- `DataLength` 决定 `VCI_CAN_OBJ.DataLen`
- 非8字节发送保持一致

### 4.3 UI链路
`后台事件 -> 轻量缓存 -> 定时批量刷新UI`

- 降低UI线程抢占
- 保持视觉实时性与交互响应平衡

### 4.4 文件链路
`帧事件 -> 内存缓冲 -> 批量写文件 -> 周期性flush/退出flush`

---

## 5. 错误处理与回滚策略

### 5.1 提交边界
按模块拆分提交，支持单点回滚：
1. UI节流
2. CSV批量写
3. Router优化
4. SendLoop阻塞读
5. SDO降分配
6. CanFrame模型重构

### 5.2 稳定性护栏
- 长度边界严格检查（所有解析入口）
- 高频路径禁止回退到隐式数组分配
- 关闭流程确保flush与资源释放

### 5.3 异常降级策略
- 保持“异常不崩主循环”原则
- 失败计数、状态上报机制不变

---

## 6. 测试与验收标准

### 6.1 功能一致性
1. 非8字节发送（2/4/6/8）DLC与内容一致
2. PDO可变长度接收解析正确
3. 主流程回归（连接、节点、SDO、测试流程、JOG、版本读取）无功能偏差

### 6.2 性能验收
1. 高帧率10分钟对比：分配速率下降、GC频率下降
2. CPU占用下降（尤其空载/中载）
3. UI流畅性提升（原始帧、趋势图）
4. 保存原始帧时吞吐稳定，无明显卡顿

### 6.3 稳定性验收
1. 长稳2~4小时运行无异常增长与死锁
2. 断连/重连与停止流程稳定
3. 退出时日志完整落盘

### 6.4 DoD
- 功能回归0阻断
- 性能可感知改善并有数据支撑
- 长稳通过
- 无新增高优先级缺陷

---

## 7. 实施顺序（方案A内部执行顺序）

虽然选择方案A一次性落地，但实现仍按以下顺序推进以降低调试复杂度：

1. UI节流 + CSV批量写
2. Router去每帧分配 + SendLoop阻塞读
3. SDO快照降分配
4. CanFrame内存模型重构（最后做，联动最大）
5. 全量回归与基准对比

该顺序不改变“方案A单次交付”的目标，仅用于降低实施风险。
