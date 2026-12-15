# Tool: dotnet CLI

Сборка solution — на стороне пользователя/CI (в среде подготовки артефактов .NET SDK может
отсутствовать; это фиксируется в отчёте этапа, §20.4 v3.2: не имитировать результат).

## Команды (репозиторий уже содержит всё необходимое)

```bash
dotnet restore src/FlowForge.sln
dotnet build src/FlowForge.sln -c Release
dotnet test  src/tests/FlowForge.Sdk.Tests/FlowForge.Sdk.Tests.csproj
```

Ожидания M0: сборка без ошибок (17 проектов, включая 13 сервисов-скелетов);
тест «pipeline order» зелёный (порядок §12 = 10 middleware).

## Замечания

- Таргет `net10.0` (.NET 10 LTS, §15); SDK-стиль csproj; общие свойства в `src/Directory.Build.props`.
- Первичный restore потребует NuGet (Polly.Core 8.x, Microsoft.Extensions.*, xunit).
- GitHub Actions-воркфлоу (build+test+jsonschema) появится в M1 — не в M0.
