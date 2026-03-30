# Repository Guidelines

## Project Structure & Module Organization
The solution file is [`MotorTester.slnx`](D:/C#prj/MotorTester/MotorTester.slnx) and is split into:
- `src/MotorTester.Core`: domain logic (protocols, settings, test sequence, power cycle).
- `src/MotorTester.Infrastructure`: hardware/protocol adapters (CANopen, Modbus, ZLG).
- `src/MotorTester.Wpf`: WPF UI (Views, ViewModels, Converters, Themes, runtime config files).
- `tests/MotorTester.Core.Tests`: xUnit tests for core logic.
- `docs` and `TestData`: manuals, plans, and sample CSV inputs.

## Build, Test, and Development Commands
- `dotnet restore MotorTester.slnx`: restore NuGet packages.
- `dotnet build MotorTester.slnx -v minimal`: build all projects.
- `dotnet run --project src/MotorTester.Wpf/MotorTester.Wpf.csproj -c Debug`: run the desktop app locally.
- `dotnet test tests/MotorTester.Core.Tests/MotorTester.Core.Tests.csproj --collect:"XPlat Code Coverage"`: run tests with coverage collection.
- `dotnet publish src/MotorTester.Wpf -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish`: create release binaries (same intent as `publish.bat`).

## Coding Style & Naming Conventions
- Use 4-space indentation and keep `Nullable`/`ImplicitUsings` enabled.
- Public types/members: `PascalCase`; locals/parameters: `camelCase`; private fields: `_camelCase`.
- Keep UI logic in `ViewModels`; keep protocol/hardware details in `Core` or `Infrastructure`.
- Prefer one class per file and name files after the primary type (for example, `MultiNodeCoordinator.cs`).
- When adding new features, design for low coupling and reusability; prefer abstractions and composable services over tightly bound implementations.

## Testing Guidelines
- Framework: xUnit (`[Fact]`, `Assert.*`) in `tests/MotorTester.Core.Tests`.
- Test class naming: `<TypeUnderTest>Tests`; method naming: `Action_ShouldExpectedResult`.
- Focus unit tests on parsing, protocol conversion, and sequencing logic in `MotorTester.Core`.
- Add or update tests in the same PR for behavior changes.

## Commit & Pull Request Guidelines
- Recent history mixes short Chinese summaries and Conventional Commit prefixes (`feat:`, `refactor:`, `style:`). Prefer: `<type>: <concise summary>`.
- Keep commits focused and atomic; avoid bundling unrelated UI + protocol + test refactors together.
- PRs should include: change summary, affected modules, test evidence (`dotnet test` result), and screenshots/GIFs for WPF UI changes.

## Encoding & Configuration Notes
- Always use UTF-8 encoding for source/docs/scripts to avoid garbled text.
- Do not commit machine-local outputs (`bin/`, `obj/`, temporary publish artifacts) unless explicitly required.


