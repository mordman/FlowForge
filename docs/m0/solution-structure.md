# M0 — Структура solution (13 сервисов)

> **EN:** Solution layout for the 13 logical services plus shared contracts, Block SDK and test projects.
> Clean Architecture inside every service (Domain → Application → Infrastructure → Api),
> co-hosting on M1 in a single compose is allowed while logical boundaries and contracts persist.

## Дерево solution

```text
FlowForge.sln
├── src/
│   ├── shared/
│   │   └── FlowForge.Contracts            # общие домены: RunState, заголовки сообщений, коды ошибок
│   ├── sdk/
│   │   ├── FlowForge.Blocks.Abstractions  # контракты блоков: IBlock, BlockContext, BlockResult,
│   │   │                                   #   Item/Batch, IBlockMiddleware, порты хранилищ
│   │   └── FlowForge.Blocks.Sdk           # конвейер 10 middleware, Telemetry, DI-расширения
│   └── services/
│       ├── FlowForge.Gateway              # 1. YARP: вход, auth, rate limiting
│       ├── FlowForge.Designer              # 2. CRUD сценариев, валидация DSL, версии, окружения
│       ├── FlowForge.Orchestrator          # 3. durable state machine, чекпойнты, resume
│       ├── FlowForge.Scheduler             # 4. cron + Polling Manager
│       ├── FlowForge.Workers               # 5. пулы io/cpu/etl/db/llm/messaging/пакеты
│       ├── FlowForge.Sandbox               # 6. изоляция выражений/скриптов/пакетов (Jint)
│       ├── FlowForge.DeviceAgent           # 7. on-prem Windows, gRPC duplex
│       ├── FlowForge.Connectors            # 8. SND/RCV/NET/MQ интеграции
│       ├── FlowForge.Identity              # 9. Keycloak/OpenIddict SSO/MFA
│       ├── FlowForge.Audit                 # 10. Audit/History: hash-chain, журнал запусков
│       ├── FlowForge.CredentialHub         # 11. учётные данные, write-only API
│       ├── FlowForge.BinaryStore           # 12. бинарные данные, dedup/refcount/TTL
│       └── FlowForge.ChatGateway           # 13. чаты/формы/согласования (SignalR)
├── tests/
│   └── FlowForge.Core.Tests               # xUnit: порядок конвейера §12 (см. PipelineOrderTests)
└── deploy/
    └── docker-compose.yml                 # dev-стенд: PG / RabbitMQ / Redis (+observability profile)
```

## Правила зависимостей (Clean Architecture)

```mermaid
flowchart TB
    Api["Api (endpoints, controllers)"] --> Application["Application (use cases, CQRS)"]
    Application --> Domain["Domain (entities, invariants)"]
    Infrastructure["Infrastructure (EF Core, RabbitMQ, S3)"] --> Application
    SDK["FlowForge.Blocks.Sdk"] --> Abstractions["FlowForge.Blocks.Abstractions"]
    Services["Сервисы"] --> Contracts["FlowForge.Contracts"]
    Blocks["Блоки (M1+)"] --> Abstractions
    Tests --> SDK & Services
```

- Зависимости только внутрь; ArchUnitNET-тесты в CI фиксируют направления.
- Блоки ссылаются **только** на `FlowForge.Blocks.Abstractions` — вся сквозная функциональность
  (логирование, метрики, retry, идемпотентность, аудит) добавляется конвейером §12.
- `FlowForge.Contracts` не зависит ни от чего; в нём нет типов, зависящих от транспортиров.

## Пулы Workers (§8)

Пул назначается типом блока: `io/cpu/etl/db/llm/messaging/пакеты` — отдельные очереди, HPA по глубине,
backpressure через `System.Threading.Channels`. Карту «тип блока → пул» ведёт Orchestrator
(параметры в реестре блоков).

## Co-hosting на M1

M1 допускает размещение нескольких сервисов в одном compose-приложении при сохранении контрактов:
взаимодействие только через шину/HTTP, никаких прямых ссылок на внутренние слои соседа.
Выделение в отдельные поды — без изменений кода (K8s-манифесты M2+).

## Что появится на последующих этапах

- **M1**: Orchestrator + Workers + Designer + Gateway + BinaryStore + CredentialHub (basic), 45 блоков L2, тесты.
- **M2**: Connectors + Identity (OAuth2-брокер), DB-группа 30 L2, окружения + Git-sync.
- **M3**: Workers.llm + векторная БД (RAG), MCP-клиент.
- **M4**: DeviceAgent gRPC-протокол (`proto/`), HW-симулятор, Sandbox-пакеты.
- **M5**: perf/chaos-стенды, observability as code, финальная закалка.
