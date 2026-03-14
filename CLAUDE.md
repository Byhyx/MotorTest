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
- **CAN I/O**: `ZlgCanBus` runs 3 dedicated background threads — receive loop (polls `VCI_Receive`, writes to a bounded `Channel<CanFrame>` capacity 8000), dispatch loop (fires `FrameReceived`), send loop (drains unbounded Tx channel). Oldest frames are dropped on Rx overflow.
- **CANopen routing**: `CanOpenRouter` routes frames by COB-ID range to registered subscribers.
- **SDO**: `SdoClient` serializes per-node with `SemaphoreSlim(1,1)`; cross-node requests run in parallel.
- **CIA402 state machine**: `MotorController` per node handles enable/disable, mode switching (velocity/position/torque/homing), and TPDO parsing.
- **Cycle engines**: `PositionCycleEngine` and `VelocityCycleEngine` in Core are `PeriodicTimer`-driven state machines for reciprocating motion. `VelocityCycleEngine` stopMs only applies between cycles, not after the final cycle.
- **Settings**: `YamlSettingsService` does atomic save (write `.tmp` then rename). Configuration file is `appsettings.yaml` with comments.
- **TestSequenceEngine**: Supports Velocity/Position/Torque modes. Threshold checks (current, torque, temperature, bus voltage min/max) run continuously every 200ms during execution. `BusVoltage=0` is skipped (data not yet received). Mode is auto-switched via `SetModeAsync` on test start.

### Native Dependencies

`ControlCAN.dll` (ZLG native, x64) must be present in the output directory. It's configured `CopyToOutputDirectory: PreserveNewest`. All P/Invoke declarations are in `ZlgNative.cs` (internal, Infrastructure-only).

## Docs

- `docs/requirements.md` — full feature requirements, CANopen object dictionary (73 entries), 37 alarm codes, mileage formula
- `docs/development-plan.md` — 7-stage plan with architecture diagrams and config schemas
- `docs/项目开发进度.md` — progress tracking (Chinese); stages 1–6 complete, stage 7 (integration & polish) planned
- `docs/电机使用说明书.PDF` — 用于参考电机控制需要发的数据，可使用pdf技能读取PDF内容

# skill
- 涉及到UI界面，需要加载frontend-design技能进行UI界面的编写