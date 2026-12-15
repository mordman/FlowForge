# FlowForge — enterprise-платформа визуальной автоматизации (аналог n8n)

> **EN:** FlowForge is an enterprise-grade visual automation platform (an n8n functional analogue for
> on-prem enterprise): a node canvas, triggers, expressions, 202 blocks in 20 groups, LLM/hardware
> support — plus SSIS-level reliability (checkpoints, compensations, environments, execution catalog).
> Currently delivered: **M0 — architecture (core merged in PR #1, completion in PR #2)**.
> RU is the working language of the project.

| | |
|---|---|
| **Терминология** | Node → **Блок**, Workflow → **Сценарий**, Execution → **Запуск (Run)** |
| **Стек** | .NET 10 (LTS), C# 14, ASP.NET Core, EF Core 10, PostgreSQL, RabbitMQ, Redis, DevExpress/DevExtreme, Serilog, OpenTelemetry, Polly, Jint |
| **Архитектура** | 13 логических сервисов, Clean Architecture + SOLID, конвейер блока из 10 middleware (§12) |
| **Реестр блоков** | [registry/block-catalog.json](registry/block-catalog.json): 202 блока / 20 групп / 45 блоков M1 |
| **DSL Сценария** | [schemas/workflow-dsl.schema.json](schemas/workflow-dsl.schema.json) (JSON Schema draft 2020-12) + [примеры](schemas/examples/) |
| **Спецификация** | [prompts/](prompts/): v3.1 (база) → v3.2 (+ раздел «20. Skills и Tools») |

## Карта репозитория

```text
prompts/               ТЗ-промпты: v3.1, v3.2-дополнение, changelog
docs/m0/               Архитектура M0: C4, sequence конвейера §12, state machine Run, структура solution
docs/adr/              ADR-0001..0004: шина (Wolverine), canvas, выражения (Jint), durability (PG)
schemas/               Workflow DSL 1.0 + примеры сценариев (валидируются в CI)
registry/              Каталог 202 блоков: группы, зрелость L0..L3, M1-набор
sdk/FlowForge.Sdk      Block SDK: контракты + конвейер 10 middleware §12 + Telemetry
src/                   FlowForge.sln: 13 сервисов + shared/(Domain, Contracts) + tests
src/docker-compose.yml dev-стенд: PG / RabbitMQ / Redis
scripts/               Валидация артефактов (DSL/реестр) — python + jsonschema
.agent/skills|tools/   Подсказки агенту: как делать этапы и какими инструментами
```

## Этапы (§17 ТЗ)

| Этап | Содержание | Статус |
|---|---|---|
| **M0** | Архитектура: C4, sequence, state machine, DSL Schema, реестр, solution, SDK + конвейер | **готово** |
| M1 | Ядро parity: 45 блоков L2, редактор, выражения, триггеры, BinaryStore basic, CredentialHub basic | следом |
| M2 | Интеграции: SND/RCV/NET/MQ/AUN/AUZ, DB-группа 30 L2, OAuth2-брокер, формы/согласования, Git-sync | — |
| M3 | LLM 16 L2, MCP-клиент, RAG, STT/TTS | — |
| M4 | HW 10 L2, DeviceAgent, Python-sandbox, внешние пакеты | — |
| M5 | Все 202 L2/L3, HA-закалка, наблюдаемость, нагрузка/chaos, документация | — |

Уровни зрелости блока: **L0** спецификация → **L1** контракт+schema+mock (dev-badge) → **L2** реализация+тесты → **L3** hardened.
В продакшн-каталоге на финале нет L0/L1.

## Быстрая проверка артефактов (та же, что в CI)

```bash
python3 scripts/validate_artifacts.py
```

Сборка .NET: `dotnet build src/FlowForge.sln` и `dotnet test src/tests/FlowForge.Sdk.Tests`
(выполняется пользователем/CI — в среде подготовки M0 нет .NET SDK, см. [docs/m0/README.md](docs/m0/README.md)).

## Ритуал поставки (§20.2 v3.2)

`main` стабилен; работа в `feature/<этап>-<тема>`; конвейерные коммиты
(`feat(sdk): …`, `docs(m0): …`); PR = чек-лист приёмки; issue на блок/сервис закрывается только через PR.
Полные правила: [AGENTS.md](AGENTS.md), [docs/adr/](docs/adr/).
