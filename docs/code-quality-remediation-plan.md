# 代码质量整改方案（Workflow3 阶段二）

## 1. 目标
- 先消除会导致崩溃、假超时、资源竞争的高风险问题。
- 再处理可维护性问题（重复逻辑、吞异常、线程阻塞）。
- 为核心业务链路补上最小可用的自动化测试保护。

## 2. 审查范围
- 项目：`MotorTester.Core`、`MotorTester.Infrastructure`、`MotorTester.Wpf`、`MotorTester.Core.Tests`
- 本方案基于 2026-03-31 本地构建与静态扫描结果制定。

## 3. 变更文件清单（计划）

### 3.1 新增文件
- `docs/code-quality-remediation-plan.md`
  - 保存本次整改方案与执行边界。
- `src/MotorTester.Wpf/Services/CommunicationConnectService.cs`
  - 抽取 CAN/Modbus 连接与配置保存公共逻辑，消除 `ConnectionViewModel` 与 `CommunicationSettingsViewModel` 重复实现（DRY）。
- `tests/MotorTester.Core.Tests/PowerCycle/PowerCycleEngineTests.cs`
  - 新增空值数据与超时分支测试（针对当前 `CS8602` 风险点）。
- `tests/MotorTester.Core.Tests/MultiNode/MultiNodeCoordinatorTests.cs`
  - 新增多节点到位判定与超时路径测试（防止误判回归）。

### 3.2 修改文件
- `src/MotorTester.Infrastructure/Zlg/ZlgCanBus.cs`
  - 保存并管理后台任务句柄；在 `Close/Dispose` 等待线程退出，避免关闭后仍访问设备。
  - 降低 `Thread.Sleep(1)` 忙等占比，改为可取消等待策略。
- `src/MotorTester.Core/PowerCycle/PowerCycleEngine.cs`
  - 修复 `result.Data` 可空解引用，消除 `CS8602`。
  - 将空 `catch` 改为“可观测日志 + 明确降级策略”。
- `src/MotorTester.Core/MultiNode/MultiNodeCoordinator.cs`
  - 替换“事件 + `Thread.Sleep(50)`”采样方式，改为确定性位置读取/缓存读取。
  - 抽离位置到位判定逻辑为独立私有方法，便于测试复用。
- `src/MotorTester.Wpf/ViewModels/SdoRealtimeMonitor.cs`
  - 移除同步 `Wait` 阻塞；改为异步停止流程并保留异常信息。
- `src/MotorTester.Core/Trend/TrendSampler.cs`
  - `Dispose` 时等待后台任务退出，替代吞异常退出路径。
- `src/MotorTester.Core/TestSequence/TestSequenceEngine.cs`
  - 收敛 `finally` 中吞异常行为，记录 `StopAsync` 失败上下文。
- `src/MotorTester.Wpf/ViewModels/ConnectionViewModel.cs`
  - 接入 `CommunicationConnectService`，删除重复连接代码。
- `src/MotorTester.Wpf/ViewModels/CommunicationSettingsViewModel.cs`
  - 接入 `CommunicationConnectService`，删除重复连接代码。
- `src/MotorTester.Wpf/MainWindow.xaml.cs`
  - 实现配置导入/导出，移除 TODO 占位逻辑。
- `src/MotorTester.Core.Tests/UnitTest1.cs`
  - 保留现有解析测试并规范命名，避免“单文件承载所有测试”继续扩散。

### 3.3 删除文件
- 无计划删除文件。

## 4. 分阶段实施顺序

## P0（必须先做，稳定性）
- 修复 `PowerCycleEngine` 两处可空解引用。
- 修复 `ZlgCanBus` 任务生命周期与关闭竞态。
- 修复 `MultiNodeCoordinator` 非确定性到位判定。

## P1（并发与可观测性）
- 处理 `SdoRealtimeMonitor`、`TrendSampler`、`TestSequenceEngine` 的阻塞/吞异常路径。
- 统一异常记录格式（模块名 + 节点号 + 操作名 + 关键参数）。

## P2（结构与 DRY）
- 新增 `CommunicationConnectService`，收敛重复连接逻辑。
- 实现配置导入/导出，补齐主流程功能闭环。

## P3（测试与门禁）
- 增补核心链路单测：PowerCycle、多节点协调。
- 目标是把“高风险问题路径”全部纳入测试。
- 可选开启：将 `CS8602` 设为构建失败门禁。

## 5. DRY 与架构约束
- 连接类流程（构造配置、连接、保存配置、错误反馈）只允许在 `CommunicationConnectService` 实现一次。
- 到位判定策略只保留一个实现入口（`MultiNodeCoordinator` 内部单一方法），避免不同路径判定规则漂移。
- 对后台循环的停止语义统一为“可取消 + 可等待退出 + 可观测异常”。

## 6. 验收标准
- `dotnet build MotorTester.slnx -v minimal` 无 `CS8602`。
- `dotnet test tests/MotorTester.Core.Tests/MotorTester.Core.Tests.csproj -v minimal` 通过。
- 关闭/重连 CAN 总线时，无悬挂后台线程与重复发送日志。
- 多节点联动运行时，不再出现由采样窗口导致的假超时。
- 两个连接 ViewModel 不再包含重复连接流程代码。

## 7. 风险与回滚
- 风险：并发流程改造可能引入行为变化（尤其是停止时序）。
- 控制：每个阶段单独提交（不混改），先完成 P0 再推进后续阶段。
- 回滚：按阶段回滚对应提交，优先保留 P0 修复。

## 8. 关键决策（已确认）
- 已确认：配置导入/导出覆盖全模块配置。
- 已确认：P2 允许新增共享服务类 `CommunicationConnectService` 做 DRY 改造。
- 已确认：采用“部分门禁”。
  - 实施：将 `CS8602`（可扩展到 `CS8604/CS8618`）加入 `WarningsAsErrors`。
  - 实施：`NU1900` 不纳入失败门禁，可通过 `WarningsNotAsErrors` 排除。

## 9. 执行结果（2026-03-31）
- 已完成 `P0/P1/P2/P3` 的核心改造与验证，主要落地如下：
  - `PowerCycleEngine` 空值解引用与异常可观测性修复。
  - `MultiNodeCoordinator` 到位判定稳定性修复（去除事件+Sleep 抖动依赖）。
  - `ZlgCanBus` 后台任务生命周期修复（关闭/释放可等待退出）。
  - `SdoRealtimeMonitor`、`TrendSampler`、`TestSequenceEngine` 阻塞/吞异常路径收敛。
  - 新增 `CommunicationConnectService` 并接入连接相关 ViewModel（DRY）。
  - `MainWindow` 完成全模块配置导入/导出（YAML）。
  - 新增 `PowerCycleEngineTests`、`MultiNodeCoordinatorTests`（共 7 项用例通过）。

## 10. 门禁命令与环境说明
- 推荐门禁命令（当前环境稳定可用）：
  - `dotnet restore MotorTester.slnx --source https://api.nuget.org/v3/index.json -v minimal`
  - `dotnet build MotorTester.slnx --no-restore -m:1 -v minimal`
  - `dotnet test MotorTester.slnx --no-build --no-restore -m:1 -v minimal`
- 验证结果：上述命令在 2026-03-31 本地执行通过（`build` 0 警告 0 错误；测试 7/7 通过）。
- 已知环境问题（不影响实际功能使用）：
  - 未显式指定 NuGet 源时，可能命中 `nuget.cdn.azure.cn` 不可达导致 `restore` 失败。
  - 默认并行构建在当前 SDK/环境下可能出现无诊断失败；使用 `-m:1` 可稳定通过。
