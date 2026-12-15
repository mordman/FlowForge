# M0 — Архитектура платформы FlowForge

> **EN:** Milestone M0 deliverables: target architecture (C4 container view), block-execution sequence,
> Run lifecycle state machine, solution structure for 13 services, Workflow DSL JSON Schema,
> block registry (202 blocks / 20 groups), Block SDK + 10-stage middleware pipeline.
> Status: **delivered** (core — PR #1, completion — PR #2). Build verification is delegated to the
> user-side / CI (no .NET SDK in the agent sandbox).

## Состав этапа M0

| Артефакт | Путь | Статус |
|---|---|---|
| C4-контейнеры, системный контекст, HA-топология | [architecture-c4.md](architecture-c4.md) | готово |
| Sequence-диаграмма исполнения блока (конвейер 10 middleware §12) | [execution-sequence.md](execution-sequence.md) | готово |
| State machine жизненного цикла Run | [run-state-machine.md](run-state-machine.md) | готово |
| Структура solution: 13 сервисов, shared, sdk, tests | [solution-structure.md](solution-structure.md) | готово |
| Workflow DSL JSON Schema (draft 2020-12) | [../../schemas/workflow-dsl.schema.json](../../schemas/workflow-dsl.schema.json) | валидировано |
| Примеры сценариев (2 шт.) | [../../schemas/examples/](../../schemas/examples/) | валидированы против схемы |
| Реестр блоков: 202 блока / 20 групп / 45 M1 | [../../registry/block-catalog.json](../../registry/block-catalog.json) | валидировано |
| Block SDK: контракты + конвейер 10 middleware §12 + Telemetry | [../../sdk/FlowForge.Sdk/](../../sdk/FlowForge.Sdk/) | скелет, компилируемая форма |
| Каркас solution: 13 сервисов + Domain/Contracts | [../../src/](../../src/) | скелет |
| ADR-0001..0004 (шина, canvas, выражения, durability) | [../adr/](../adr/) | принято |
| Промпты v3.1 / v3.2 (раздел «20. Skills и Tools») | [../../prompts/](../../prompts/) | зафиксирован |
| Валидатор артефактов (python + jsonschema) | [../../scripts/validate_artifacts.py](../../scripts/validate_artifacts.py) | в CI M1 |

## Чек-лист приёмки M0 (§17)

- [x] Mermaid: C4-контейнеры уровня системы и контекст — `architecture-c4.md`
- [x] Mermaid: sequence исполнения блока с конвейером 10 middleware в порядке §12 — `execution-sequence.md`
- [x] Mermaid: state machine Run (pause/resume/cancel/retry-from-node) — `run-state-machine.md`
- [x] JSON Schema DSL 1.0 (draft 2020-12, `$defs`, `additionalProperties:false`) — валидна, примеры проходят
- [x] Реестр блоков: 202 блока, 20 групп, 45 блоков M1 — совпадает с Приложением А поэлементно
- [x] Структура solution: 13 логических сервисов на диске + Domain + Contracts + Sdk + Sdk.Tests
- [x] Block SDK: контракты `IBlock`/`BlockContext`/`BlockResult` + конвейер 10 middleware в порядке §12
- [x] Секреты не попадают в DSL: в примерах только `credentialRef: cred://…`
- [x] Документация с Mermaid (без бинарных картинок)
- [ ] Сборка и тесты — делегировано стороне пользователя/CI (см. допущения)

## Допущения M0

1. В среде агента нет .NET SDK: C#-код написан в компилируемой форме (net10.0, C# 14),
   сборка и `dotnet test` выполняются на стороне пользователя или в CI (GitHub Actions добавит M1).
2. Выбор шины зафиксирован в [ADR-0001](../adr/ADR-0001-message-bus.md): **Wolverine (MIT)**;
   MassTransit v9 отброшен из-за коммерческой лицензии (v8 остаётся Apache-2.0).
3. Модель данных Run/блока отражает §1 ТЗ (терминология: Блок/Сценарий/Запуск).

## Следующий этап

**M1 — ядро parity (45 блоков L2)** по Приложению А: см. трекинг-issue M1 в репозитории.
