# FlowForge — диаграмма потоков вызова (call flow)

> **EN:** End-to-end call flow of the platform: clients → Gateway (REST/SignalR/Scheduler) →
> graph engine → 10-middleware block pipeline (§12) → blocks → external systems, with durable
> persistence and live event broadcasting. Color-coded Mermaid; terminology: **Блок**, **Сценарий**,
> **Запуск (Run)**.

Диаграмма отражает фактический runtime M5 (co-host §8): Gateway публикует REST `/api/v1`,
SignalR-хабы и шедулер; движок исполняет DAG сценария in-process; состояние Run durable
хранится через EF Core (SQLite по умолчанию, PostgreSQL в проде); события уходят в UI
через декоратор `BroadcastingRunStore`.

## Легенда цветов

| Цвет | Слой |
|---|---|
| 🔵 синий | клиенты (редактор, API-потребители, Scalar, ChatGateway, DeviceAgent) |
| 🟠 оранжевый | Gateway — транспортная граница (REST, SignalR, шедулер) |
| 🟢 зелёный | ядро исполнения (движок графа, конвейер, реестр блоков) |
| 🟣 фиолетовый | блоки и внешние системы (бизнес-логика и сайд-эффекты) |
| 🩵 бирюзовый | персистентность (EF Core, креды, хранилище бинарей) |
| 🟡 жёлтый | наблюдаемость (OpenTelemetry → Prometheus/Grafana) |

## Полный поток вызова

```mermaid
flowchart TB
    subgraph clients["Клиенты"]
        ED["Редактор /editor<br/>канвас MVP (ADR-0005)"]
        SC["Scalar UI /scalar<br/>интерактивная документация (ADR-0006)"]
        API["API-потребитель<br/>REST /api/v1"]
        CG["ChatGateway<br/>чат-сессии (§8, M3.4)"]
        DA["DeviceAgent<br/>hardware-агент (§8, M4.2)"]
    end

    subgraph gw["FlowForge.Gateway — co-host (§8)"]
        REST["REST /api/v1<br/>blocks · workflows · runs · forms · approvals<br/>credentials · sync · templates · health"]
        OAS["OpenAPI /openapi/v1.json"]
        HUB["SignalR /hubs/runs<br/>события run.* / block.*"]
        AHUB["SignalR /hubs/agents<br/>reverse-tunnel DeviceAgent"]
        SCH["SchedulerHostedService<br/>Cronos: cron · misfire · overlap (TIM-01)"]
    end

    subgraph core["Ядро исполнения"]
        RE["RunExecutor (GraphEngine)<br/>DAG · Batch-волны · itemMode · onError<br/>ветвление по портам · контейнеры · resume"]
        REG["BlockRegistry<br/>202 Std-блока + CUSTOM.*"]
        BP["BlockPipeline (§12)<br/>10 middleware вокруг блока"]
        BLK["Блоки: ETL/FLW/VAR/SCR/OPS/DB/NET/MQ<br/>LLM/HW/DOC/INT… — бизнес-логика"]
    end

    subgraph store["Персистентность (EF Core 10)"]
        BRS["BroadcastingRunStore<br/>декоратор IRunStore: save + broadcast"]
        DB[("SQLite (dev) / PostgreSQL (prod)<br/>runs · block_runs · checkpoints · workflows<br/>schedules · credentials · audit")]
        CR["DbCredentialHub<br/>AES-GCM · write-only (§7)"]
        FS["IFileStorage / IBinaryStore<br/>файлы и бинарные артефакты"]
    end

    subgraph ext["Внешние системы (сайд-эффекты блоков)"]
        HTTP["HTTP/API · LLM-провайдеры · MCP"]
        SQL["БД: PostgreSQL · MSSQL · MySQL · …"]
        MQ["RabbitMQ · Kafka · MQTT · Redis"]
        HW["Устройства: USB / COM / GPIO"]
    end

    subgraph obs["Наблюдаемость (§11)"]
        OTEL["OpenTelemetry<br/>трейсы + метрики (FlowForge.Blocks)"]
        COL["OTel Collector → Prometheus → Grafana"]
    end

    ED -->|"REST: сценарии, запуски, статусы"| REST
    ED -.->|"live-статусы run-event"| HUB
    SC -.->|"читает документ"| OAS
    API --> REST
    CG -->|"POST /internal/chat-runs"| REST
    REST -.->|"HttpChatSessionStore / HttpChatNotifier"| CG
    DA <-->|"команды / результаты"| AHUB

    SCH -->|"due-расписание → ExecuteAsync"| RE
    REST -->|"POST /runs → 202 + runId (фон)"| RE
    REST -->|"формы / согласования / events → ResumeAsync"| RE
    RE --> REG
    RE -->|"узел → InvokeAsync"| BP
    BP -->|"ExecuteAsync(BlockContext)"| BLK
    BLK --> HTTP
    BLK --> SQL
    BLK --> MQ
    BLK -->|"HW-блоки → IHardwareGateway"| HW
    AHUB -.->|"HW-команды агенту"| HW

    RE -->|"SaveAsync(RunState) после узла"| BRS
    BRS --> DB
    BRS -->|"новые события → группа runId"| HUB
    REST --> CR
    BLK --> FS

    BP -.->|"spans / метрики"| OTEL
    RE -.-> OTEL
    OTEL -->|"OTLP (env OTEL_EXPORTER_OTLP_ENDPOINT)"| COL

    classDef client fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef gateway fill:#ffedd5,stroke:#ea580c,color:#7c2d12
    classDef engine fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef block fill:#ede9fe,stroke:#7c3aed,color:#4c1d95
    classDef persist fill:#cffafe,stroke:#0891b2,color:#164e63
    classDef observ fill:#fef9c3,stroke:#ca8a04,color:#713f12

    class ED,SC,API,CG,DA client
    class REST,OAS,HUB,AHUB,SCH gateway
    class RE,REG,BP engine
    class BLK,HTTP,SQL,MQ,HW block
    class BRS,DB,CR,FS persist
    class OTEL,COL observ
```

## Жизненный цикл Запуска (последовательность)

```mermaid
sequenceDiagram
    autonumber
    participant C as Клиент (редактор / API)
    participant G as Gateway REST /api/v1
    participant R as RunExecutor (GraphEngine)
    participant P as BlockPipeline §12
    participant B as Блок
    participant S as BroadcastingRunStore → БД
    participant H as SignalR /hubs/runs

    C->>G: POST /runs { workflowId, params, environment }
    G-->>C: 202 Accepted { runId } (исполнение в фоне)
    G->>R: ExecuteAsync(definition, RunOptions)
    R->>S: RunState: Running, узлы Pending
    S->>H: run.started

    rect rgb(220, 252, 231)
        note over R,B: Batch-волна: узлы без зависимостей исполняются параллельно
        loop каждый узел волны
            R->>P: InvokeAsync(BlockContext)
            note over P: 1 CorrelationLogging · 2 MetricsTracing · 3 Audit<br/>4 Permission · 5 Validation · 6 IdempotencyCache<br/>7 Timeout · 8 Resilience · 9 EffectJournalOutbox
            P->>B: ExecuteAsync (бизнес-логика)
            B-->>P: BlockResult { порты → items }
            note over P: 10 Checkpoint: persist после commit эффекта
            P-->>R: результат узла
            R->>S: SaveAsync(RunState) — чекпойнт узла
            S->>H: block.started / block.completed
        end
    end

    alt сценарий ждёт внешнего события (форма / согласование / WaitEvent)
        R->>S: RunState: Paused, waitingNode
        S->>H: run.paused
        C->>G: POST /forms/{wf}/{node} · /approvals/{token} · /runs/{id}/events
        G->>R: ResumeAsync(runId, событие)
        R->>S: продолжение с чекпойнтов (без дублей эффектов)
    else все узлы завершены
        R->>S: RunState: Succeeded / Failed
        S->>H: run.succeeded / run.failed
    end

    C->>G: GET /runs/{id} — итоговый статус, узлы, события
```

## Конвейер блока (§12) — порядок фиксирован тестом

Порядок регистрации: [`BlockPipelineBuilder.UseDefaults()`](../../src/sdk/FlowForge.Blocks.Sdk/BlockPipeline.cs);
архитектурный тест: [`PipelineOrderTests`](../../tests/FlowForge.Core.Tests/PipelineOrderTests.cs).
Изменение порядка — только через ADR (§18.6).

| # | Middleware | Ответственность |
|---|---|---|
| 1 | `CorrelationLogging` | correlationId/traceId в лог-скоупах |
| 2 | `MetricsTracing` | span `block {type}`, метрики executions/duration/errors |
| 3 | `Audit` | аудит success/failure/denial на любом выходе |
| 4 | `Permission` | RBAC / проектные роли / credential-use (§13) |
| 5 | `Validation` | JSON Schema входов и конфига блока |
| 6 | `IdempotencyCache` | idempotencyKey: succeeded → short-circuit результатом |
| 7 | `Timeout` | linked CTS, total timeout узла |
| 8 | `Resilience` | Polly v8: retry / circuit breaker / throttle / bulkhead |
| 9 | `EffectJournalOutbox` | intent до сайд-эффекта, externalId после |
| 10 | `Checkpoint` | persist результата после commit эффекта (§9) |

## Где в коде

| Узел диаграммы | Файл |
|---|---|
| REST `/api/v1`, OpenAPI, Scalar | [`src/services/FlowForge.Gateway/Program.cs`](../../src/services/FlowForge.Gateway/Program.cs) |
| SignalR-хабы | [`RunsHub.cs`](../../src/services/FlowForge.Gateway/RunsHub.cs), [`AgentHub.cs`](../../src/services/FlowForge.Gateway/AgentHub.cs) |
| Шедулер TIM-01 | [`SchedulerHostedService.cs`](../../src/services/FlowForge.Gateway/SchedulerHostedService.cs) |
| Broadcast событий | [`RunEventBroadcaster.cs`](../../src/services/FlowForge.Gateway/RunEventBroadcaster.cs) |
| Движок графа / RunExecutor | [`src/core/FlowForge.GraphEngine/RunExecutor.cs`](../../src/core/FlowForge.GraphEngine/RunExecutor.cs) |
| Конвейер §12 | [`src/sdk/FlowForge.Blocks.Sdk/BlockPipeline.cs`](../../src/sdk/FlowForge.Blocks.Sdk/BlockPipeline.cs) |
| Реестр блоков | [`src/sdk/FlowForge.Blocks.Sdk/BlockRegistry.cs`](../../src/sdk/FlowForge.Blocks.Sdk/BlockRegistry.cs), [`registry/block-catalog.json`](../../registry/block-catalog.json) |
| Персистентность | [`src/infra/FlowForge.Persistence`](../../src/infra/FlowForge.Persistence/) |
| Креды | [`src/infra/FlowForge.Credentials`](../../src/infra/FlowForge.Credentials/) |
| Наблюдаемость | [`TelemetrySetup.cs`](../../src/services/FlowForge.Gateway/TelemetrySetup.cs), [`infra/observability`](../../infra/observability/) |

Смежные диаграммы: [C4-контейнеры](../m0/architecture-c4.md),
[sequence исполнения блока (M0-контракт)](../m0/sequence-block-execution.md),
[state machine Run](../m0/run-state-machine.md).
