# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build & Run

```bash
# Build entire solution
dotnet build

# Run the WPF app (must be x64)
dotnet run --project src/MotorTester.Wpf

# Run tests
dotnet test tests/MotorTester.Core.Tests

# Run a single test
dotnet test tests/MotorTester.Core.Tests --filter "FullyQualifiedName~TestClassName.MethodName"

# Publish self-contained single-file x64
dotnet publish src/MotorTester.Wpf -c Release -r win-x64 --self-contained

# Or use the provided batch script
publish.bat
```

The solution file uses the newer `.slnx` format (`MotorTester.slnx`), not `.sln`.

## Architecture

This is a WPF desktop app for controlling servo motors over a ZLG USBCAN2 CAN bus adapter using the CANopen CIA301/CIA402 protocol. It's a clean-architecture refactor of a legacy WinForms app.

**Layer dependency:** `Wpf → Core + Infrastructure`, `Infrastructure → Core`, `Core` is pure .NET with no WPF or hardware deps.

```
MotorTester.Core/           — domain interfaces, models, protocol engines (net9.0)
MotorTester.Infrastructure/ — ZLG P/Invoke + CANopen protocol impl (net9.0-windows, unsafe)
MotorTester.Wpf/            — WPF UI + ViewModels + DI root (net9.0-windows, x64)
MotorTester.Core.Tests/     — unit tests
```

### Key Patterns

- **MVVM**: Views are pure XAML data bindings. ViewModels use `CommunityToolkit.Mvvm` and have zero WPF type references.
- **DI**: All singletons wired in `App.xaml.cs`. `IUiDispatcher` abstracts `Dispatcher.Invoke` so Core/Infrastructure never touch WPF.
- **Multi-node architecture**: Each node gets its own workspace with isolated ViewModels (MotorControl, Parameters, TrendChart, TestSequence, PowerCycle). `NodeWorkspaceManager` manages node lifecycle and workspace creation.
- **Concurrency control**: `NodeCommandBroker` enforces write-read separation per node (1 write + 1 read allowed, write-write blocked). Cross-node operations run in parallel.
- **CAN I/O**: `ZlgCanBus` runs 3 dedicated background threads — receive loop (polls `VCI_Receive`, writes to a bounded `Channel<CanFrame>` capacity 8000), dispatch loop (fires `FrameReceived`), send loop (drains unbounded Tx channel). Oldest frames are dropped on Rx overflow.
- **CANopen routing**: `CanOpenRouter` routes frames by COB-ID range to registered subscribers.
- **SDO**: `SdoClient` serializes per-node with `SemaphoreSlim(1,1)`; cross-node requests run in parallel.
- **CIA402 state machine**: `MotorController` per node handles enable/disable, mode switching (velocity/position/torque/homing), and TPDO parsing.
- **Cycle engines**: `PositionCycleEngine` and `VelocityCycleEngine` in Core are `PeriodicTimer`-driven state machines for reciprocating motion. `VelocityCycleEngine` stopMs only applies between cycles, not after the final cycle.
- **Settings**: `YamlSettingsService` does atomic save (write `.tmp` then rename). Configuration file is `appsettings.yaml` with comments.
- **TestSequenceEngine**: Supports Velocity/Position/Torque modes. Threshold checks (current, torque, temperature, bus voltage min/max) run continuously every 200ms during execution. `BusVoltage=0` is skipped (data not yet received). Mode is auto-switched via `SetModeAsync` on test start.
- **PDO configuration**: `TpdoConfigurator` and `RpdoConfigurator` handle TPDO1-4 and RPDO1-4 mapping. Configuration requires Pre-Operational state. Mappable objects defined in `pdo_mappable_objects.csv`.
- **Modbus RTU**: `ModbusRtuClient` implements FC03/FC04/FC06/FC10 with manual CRC16. Used for load sequence testing and power cycle control.

### Native Dependencies

`ControlCAN.dll` (ZLG native, x64) must be present in the output directory. It's configured `CopyToOutputDirectory: PreserveNewest`. All P/Invoke declarations are in `ZlgNative.cs` (internal, Infrastructure-only).

## Project Status

**Current state**: Stages 1-17 complete (as of 2026-06-08). Core functionality fully implemented including multi-node management, PDO configuration, Modbus RTU, power cycle testing, and data export features.

**Completed features**:
- Multi-node workspace with isolated ViewModels per node
- Write-read concurrency control via NodeCommandBroker
- TPDO/RPDO configuration UI with 56 mappable objects
- Modbus RTU load sequence testing
- Power cycle testing with position/velocity modes
- IndustrialFlat UI theme with semantic button colors
- Frame filtering, CSV/XLSX export with full decoding
- Multi-node linkage with interpolation mode
- Alarm codes CSV configuration, temperature threshold split
- Curve chart export with statistics

## Configuration Files

All configuration/data/persistence files live under three output directories (same layout in `src/MotorTester.Wpf/`):

- `config/appsettings.yaml` — main settings (connection, protocol, motor control defaults, mileage calculation)
- `config/AlarmCode.csv` — alarm code description table
- `data/parameters.csv` — object dictionary parameters (editable, loaded at startup)
- `data/pdo_mappable_objects.csv` — mappable objects for PDO configuration UI
- `data/mapping/tpdo-mapping.json` — TPDO1-4 mapping reference (currently unused at runtime; mappings live in `appsettings.yaml` → `TpdoMapping`)
- `data/MotorParams/` — firmware parameter CSV sets by reduction ratio / station
- `data/DynamometerTables/` — dynamometer torque range tables
- `persist/kilometer.csv` — mileage persistence (auto-saved on exit)
- `persist/nodes/modbus_node_{id}.yaml` — per-node Modbus peripheral settings
- `persist/nodes/test_sequence_node_{id}.yaml` — per-node durability test settings
- `persist/TestData/` — default test record files
- `persist/logs/` — application logs

`LegacyLayoutMigrator` moves any legacy root-level files into the new layout on startup (only when the target does not already exist); `publish.bat` mirrors the same layout in the publish folder.

## Important Implementation Notes

- **Node workspace isolation**: Each node has independent ViewModel instances. Never share state across nodes.
- **Concurrency rules**: Same node allows 1 write + 1 read concurrently. Write-write conflicts are blocked with source indication.
- **PDO configuration flow**: Must switch to Pre-Operational → configure → switch to Operational. Timeout is 10s with 3 retries.
- **Position arrival detection**: Uses `|actualPos - targetPos| ≤ window` instead of status word bit10 to avoid driver delay.
- **Threshold monitoring**: Runs every 200ms during test execution. `BusVoltage=0` is skipped (not yet received).
- **Magic numbers**: Use `Cia402ObjectDictionary` constants instead of hardcoded addresses (e.g., `Cia402ObjectDictionary.Controlword` not `0x6040`).
- **UI height**: Never set fixed `Height` on inputs. Use `Padding` to allow DPI scaling (TextBox: `6,5`, Button: `12,5`).
- **JOG buttons**: Must use `MouseDown`/`MouseUp`/`MouseLeave` events in code-behind, not `ICommand` (Button.Click doesn't support press-and-hold).
- **每次提交到远程仓库都需要更改软件版本号**
- **自动升级/发布流程**：`<Version>` 同时作为客户端当前版本（状态栏动态读取）和 Release Tag `v{Version}`；`publish.bat` 生成 `publish/`（主程序 + `MotorTester.Updater.exe`）和 `dist/MotorTester_v{Version}_win-x64.zip` + `.sha256`。在 GitHub Release（仓库 `Byhyx/MotorTest`，公开）上传两个附件；客户端通过 `/releases/latest` 检查/下载并交给独立 `MotorTester.Updater` 项目替换重启（保留 `config/appsettings.yaml`、`data/parameters.csv`、`persist/`、`logs/`）。
- **一键发布**：改完代码并更新 `<Version>` 后运行 `release.bat "提交说明"`（`tools/release.py`）：同步 Updater 版本 → `publish.bat` → git 提交 → 推送 master → 打 tag `v{Version}` → 创建 GitHub Release 并上传 zip/`.sha256`（digest 一致则跳过上传）。支持 `--dry-run`/`--skip-build`/`--yes`/`--proxy URL`/`--notes TEXT`；同一版本已有远程 tag 且工作区有改动时会报错提醒先升版本。master 规则集已给 Repository admin 配置 bypass。

## Docs

- `docs/requirements.md` — full feature requirements, CANopen object dictionary (73 entries), 37 alarm codes, mileage formula
- `docs/development-plan.md` — architecture diagrams, config schemas, stage-by-stage plan
- `docs/项目开发进度.md` — detailed progress tracking (Chinese); stages 1-17 complete
- `docs/电机使用说明书.PDF` — motor control reference manual (Chinese)