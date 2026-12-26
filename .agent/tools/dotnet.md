# Tool: dotnet CLI

Сборка и тесты — локально и в CI (`.github/workflows/build.yml`: build + test Release +
валидация артефактов python/jsonschema). Требуется .NET SDK с поддержкой `net10.0`
(SDK 10+; рантайм .NET 10 для запуска).

## Команды

```bash
dotnet restore src/FlowForge.sln
dotnet build src/FlowForge.sln -c Release
dotnet test  src/FlowForge.sln -c Release --no-build --blame-hang-timeout 3m
dotnet run --project src/services/FlowForge.Gateway   # REST :5000, SQLite по умолчанию
```

Ожидания: сборка без ошибок (35 проектов в sln, все csproj существуют на диске);
тест «pipeline order» зелёный (порядок §12 = 10 middleware); все тест-проекты зелёные.

## Замечания

- Таргет `net10.0` (.NET 10 LTS, §15); SDK-стиль csproj; свойства задаются в каждом csproj.
- Версии пакетов Microsoft.Extensions.* / EF Core / ASP.NET Core выравниваются по всему sln
  (явная ссылка ниже транзитивной = NU1605 «понижение версии»).
- Первичный restore требует NuGet (Polly.Core 8.x, Jint 4.x, EF Core 10, xunit и др.).
- Известные предупреждения restore: NU1701 `Novell.Directory.Ldap 2.2.1` (net4x-совместимость,
  LDAP-блок AUN) — принятый риск, не блокирует сборку.
- SixLabors ImageSharp 3.1.x / Drawing 2.1.x — Split License, Apache-2.0-ветка применима
  (FlowForge — Apache-2.0). Линия 3.2.x добавляет MSBuild-enforcement лицензии в Release —
  апгрейд только через отдельное лицензионное решение (§15).
