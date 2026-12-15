# Skill: каркас .NET solution

`src/FlowForge.sln`: 17 проектов — 13 сервисов (`src/services/*`) + `src/shared/FlowForge.Domain` +
`src/shared/FlowForge.Contracts` + `sdk/FlowForge.Sdk` + `src/tests/FlowForge.Sdk.Tests`.

## Правила

1. **Clean Architecture в каждом сервисе** (§8): `Domain → Application → Infrastructure → Api`,
   зависимости только внутрь; ArchUnitNET в CI (M1). Слои физически появятся с M1 — пока Program.cs-скелет.
2. **Co-hosting M1 допустим** в одном compose при сохранении контрактов: сервисы общаются через
   шину/HTTP, не напрямую во внутренние слои соседа.
3. **`sdk/FlowForge.Sdk`** — единственная точка расширения для блоков: блоки зависят только от
   SDK-контрактов; сквозная функциональность — в конвейере §12 (`Pipeline.cs`), не в блоках.
4. Таргет: `net10.0`, C# 14, `Nullable/ImplicitUsings` enable; общие свойства — `src/Directory.Build.props`.
5. Порядок конвейера §12 покрыт тестом (архитектурный «pipeline order», §16) — трогать только через ADR.
6. **Санити до PR**: каждый проект в sln существует на диске (csproj по пути из sln-строки);
   ProjectReference-пути разрешаются относительно csproj (сервисы: `..\..\shared\…`, `..\..\..\sdk\…`).
7. В среде подготовки артефактов может не быть .NET SDK: пишем компилируемую форму, сборку
   выполняет пользователь/CI — это фиксируется в отчёте этапа (не молча, §20.4).
