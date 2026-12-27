# Skill: каркас .NET solution

`src/FlowForge.sln`: **35 проектов** — 13 сервисов (`src/services/*`) + 2 ядра
(`src/core/GraphEngine`, `src/core/Expressions`) + `src/blocks/FlowForge.Blocks.Std` (202 блока) +
2 SDK (`src/sdk/FlowForge.Blocks.Abstractions`, `src/sdk/FlowForge.Blocks.Sdk`) +
3 infra (`src/infra/Persistence`, `src/infra/Storage`, `src/infra/Credentials`) +
`src/shared/FlowForge.Contracts` + 12 тест-проектов (`tests/*`) +
`examples/InnValidator` (CUSTOM-блок).

## Правила

1. **Clean Architecture** (§8): зависимости только внутрь (`Contracts/Abstractions ← core ← blocks ← services`);
   сервисы-скелеты M0 сосуществуют с co-host Gateway M1+ (границы сохраняются контрактами).
2. **Co-hosting допустим** (§8): Gateway несёт REST + SignalR + шедулер; сервисы общаются через
   контракты SDK/HTTP, не напрямую во внутренние слои соседа.
3. **SDK — единственная точка расширения для блоков**: `FlowForge.Blocks.Abstractions` (контракты) +
   `FlowForge.Blocks.Sdk` (конвейер §12, DI, реестр). Блоки зависят только от SDK;
   сквозная функциональность — в конвейере (`BlockPipeline.cs`), не в блоках.
4. Таргет: `net10.0`, C# 14 (`LangVersion 14`), `Nullable/ImplicitUsings` enable;
   общие свойства задаются в каждом csproj (файла `Directory.Build.props` в репозитории нет).
5. Порядок конвейера §12 покрыт тестом `tests/FlowForge.Core.Tests/PipelineOrderTests.cs` —
   трогать только через ADR.
6. **Санити до PR**: каждый проект в sln существует на диске (csproj по пути из sln-строки);
   ProjectReference-пути разрешаются относительно csproj (сервисы: `..\..\sdk\…`, `..\..\shared\…`;
   тесты: `..\..\src\…`). Версии Microsoft.Extensions.*/EF Core выравниваются по всему sln
   (рассинхрон = NU1605/NU1608).
7. Сборка и тесты: `dotnet build src/FlowForge.sln` и `dotnet test src/FlowForge.sln`
   (CI гоняет Release; локально допустим Debug). Недоступный SDK — фиксировать в отчёте (§20.4).
