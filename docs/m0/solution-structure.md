# M0 · Структура solution

## Дерево

```
FlowForge/
├── .agent/                  # подсказки агенту: skills (как) и tools (чем)
├── docs/
│   ├── m0/                  # C4, sequence, state machine, структура solution
│   └── adr/                 # ADR-0001..0004 + далее
├── prompts/                 # v3.1 + v3.2-дополнение (Skills & Tools)
├── registry/                # block-catalog.json — 202 блока / 20 групп
├── schemas/                 # workflow-dsl.schema.json + examples/
├── sdk/
│   └── FlowForge.Sdk/       # Block SDK: IBlock, конвейер middleware
└── src/
    ├── FlowForge.sln
    ├── Directory.Build.props # net10.0, nullable, warnings-as-errors
    ├── docker-compose.yml   # infra (pg/rabbit/redis) + сервисы (M1+)
    ├── shared/
    │   ├── FlowForge.Domain/        # примитивы: TenantId, RunId, ...
    │   └── FlowForge.Contracts/     # message headers, события SignalR, команды
    ├── services/                  # 13 сервисов — Clean Architecture
    │   ├── FlowForge.Gateway/
    │   ├── FlowForge.Designer/
    │   ├── FlowForge.Orchestrator/
    │   ├── FlowForge.Scheduler/
    │   ├── FlowForge.Workers/
    │   ├── FlowForge.Sandbox/
    │   ├── FlowForge.DeviceAgent/
    │   ├── FlowForge.Connectors/
    │   ├── FlowForge.Identity/
    │   ├── FlowForge.Audit/
    │   ├── FlowForge.CredentialHub/
    │   ├── FlowForge.BinaryStore/
    │   └── FlowForge.ChatGateway/
    └── tests/
        └── FlowForge.Sdk.Tests/     # порядок конвейера, item-модель
```

## Clean Architecture (каждый сервис, при росте кода с M1)

```
services/FlowForge.<Service>/
├── Domain/          # сущности, value objects, доменные события
├── Application/     # use cases (CQRS), интерфейсы
├── Infrastructure/  # EF Core, RabbitMQ, внешние клиенты
└── Api/             # HTTP/gRPC endpoints, минимальный хост
```

Зависимости только внутрь (Domain не ссылается ни на кого). Проверяется ArchUnitNET-тестом (запланирован в M1).

## 13 сервисов — кратко

| # | Сервис | Обязанности M0-скелета |
|---|---|---|
| 1 | Gateway | YARP-роуты к сервисам, healthz |
| 2 | Designer | CRUD Сценариев, валидация DSL по схеме (M1) |
| 3 | Orchestrator | durable Run, чекпойнты, resume, pause/cancel (M1) |
| 4 | Scheduler | cron/interval/misfire (M1) + polling cursors |
| 5 | Workers | пулы исполнения блоков, конвейер middleware (M1) |
| 6 | Sandbox | изоляция SCR-групп и внешних пакетов (M4) |
| 7 | DeviceAgent | on-prem HW-агент, gRPC duplex (M4) |
| 8 | Connectors | вебхуки/IMAP/MQTT триггеры (M2) |
| 9 | Identity | OIDC вход платформы (M2) |
| 10 | Audit | журнал Run + hash-chain аудит (M1: базовый) |
| 11 | CredentialHub | учётные данные, write-only API (M1: базовый) |
| 12 | BinaryStore | BinaryRef, TTL, signed URL (M1: базовый) |
| 13 | ChatGateway | чаты/формы/согласования (M2) |

## Co-hosting (M1) и деплой

- M0/M1: сервисы работают в одном docker-compose (co-hosting допустим при сохранении логических контрактов).
- M2+: выделение пулов воркеров по группам блоков (io/etl/db/llm/messaging) — независимо масштабируемые.
- M5: K8s (HPA по глубине очередей, PDB, пробы) — см. критерии §10 промпта v3.2.
