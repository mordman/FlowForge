# FlowForge — enterprise-платформа визуальной автоматизации (аналог n8n)

> **EN:** FlowForge is an enterprise-grade visual automation platform (an n8n functional analogue for
> on-prem enterprise): a node canvas, triggers, expressions, 202 blocks in 20 groups, LLM/hardware
> support — plus SSIS-level reliability (checkpoints, compensations, environments, execution catalog).
> Delivered through **M5: все 202 блока каталога на L2, hardening (наблюдаемость, безопасность, HA-сага),
> нагрузка и документация**. RU is the working language of the project.

| | |
|---|---|
| **Терминология** | Node → **Блок**, Workflow → **Сценарий**, Execution → **Запуск (Run)** |
| **Стек** | .NET 10 (LTS), C# 14, ASP.NET Core, EF Core 10, PostgreSQL, RabbitMQ, Redis, Serilog, OpenTelemetry 1.22, Roslyn |
| **Архитектура** | 13 логических сервисов, Clean Architecture + SOLID, конвейер блока из 10 middleware (§12) |
| **Реестр блоков** | [registry/block-catalog.json](registry/block-catalog.json): 202 блока / 20 групп — **все реализованы (L2)** |
| **DSL Сценария** | [schemas/workflow-dsl.schema.json](schemas/workflow-dsl.schema.json) (JSON Schema draft 2020-12) + [примеры](schemas/examples/) |
| **Тесты** | 12 тест-проектов, **476 тестов**, CI: build+tests + валидация артефактов (реестр/DSL/примеры) |
| **Спецификация** | [prompts/](prompts/): v3.1 (база) → v3.2 (+ раздел «20. Skills и Tools») |

## Карта репозитория

```text
prompts/               ТЗ-промпты: v3.1, v3.2-дополнение, changelog
docs/m0..m5/           Архитектура и отчёты этапов; docs/adr/ — ADR-0001..0004
schemas/               Workflow DSL 1.0 + примеры сценариев (валидируются в CI)
registry/              Каталог 202 блоков: группы, зрелость L0..L3
src/                   FlowForge.sln: 13 сервисов + core/(GraphEngine, Expressions)
                       + blocks/Std (202 блока) + shared/ + infra/ + sdk/
tests/                 12 тест-проектов: движок, блоки, сервисы, интеграции
src/docker-compose.yml dev-стенд: PG / RabbitMQ / Redis
infra/observability/   Стек наблюдаемости as code: otel-collector + Prometheus + Grafana
load/                  Нагрузка: k6-профиль + smoke (LoadSmokeTests в CI)
examples/InnValidator/ Сторонний блок-расширение (CUSTOM.*) поверх Block SDK
scripts/               Валидация артефактов (DSL/реестр) — python + jsonschema
.agent/skills|tools/   Подсказки агенту: как делать этапы и какими инструментами
```

## Этапы (§17 ТЗ) — все этапы завершены

| Этап | Содержание | Статус |
|---|---|---|
| **M0** | Архитектура: C4, sequence, state machine, DSL Schema, реестр, solution, SDK + конвейер | **готово** |
| **M1** | Ядро parity: 45 блоков L2, редактор, выражения, триггеры, BinaryStore, CredentialHub, REST API v1 | **готово** |
| **M2** | Интеграции: SND/RCV/NET/MQ/AUN/AUZ, DB-группа 30 L2, OAuth2-брокер, формы/согласования, Git-sync | **готово** |
| **M3** | LLM 16 L2, MCP-клиент, RAG, STT/TTS | **готово** |
| **M4** | HW 10 L2, DeviceAgent, Python-sandbox, внешние пакеты | **готово** |
| **M5** | Все 202 L2 (M5.1a-e), hardening: наблюдаемость OTel §11 / безопасность §13 / сага §9 (M5.2a-c), нагрузка smoke+k6 (M5.3a), документация (M5.3b) | **готово** |

## Запуск

```bash
dotnet build src/FlowForge.sln
dotnet test src/FlowForge.sln                      # 476 тестов
dotnet run --project src/services/FlowForge.Gateway # REST /api/v1 + hubs; SQLite по умолчанию
# наблюдаемость: docker compose -f infra/observability/docker-compose.yml up -d  (Grafana :3000)
# нагрузка:      FLOWFORGE_BASE=http://localhost:5000 k6 run load/k6/runs.js
```

Проверка артефактов (та же, что в CI): `python3 scripts/validate_artifacts.py`

## Ритуал поставки (§20.2 v3.2)

`main` стабилен; работа в `feature/<этап>-<тема>`; конвейерные коммиты
(`feat(sdk): …`, `docs(m0): …`); PR = чек-лист приёмки; issue на блок/сервис закрывается только через PR.
Полные правила: [AGENTS.md](AGENTS.md), [docs/adr/](docs/adr/).
