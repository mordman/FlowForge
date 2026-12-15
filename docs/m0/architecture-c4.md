# M0 — Архитектура: C4 (контекст и контейнеры)

> **EN:** C4 system-context and container views of FlowForge, plus HA topology.
> Diagrams are Mermaid code only (no binary images) per the delivery rules (§20.4).

## 1. C4 Level 1 — системный контекст

Терминология платформы: **Блок** (Node), **Сценарий** (Workflow), **Запуск** (Run).

```mermaid
flowchart TB
    subgraph people ["Люди"]
        ED["Редактор сценариев (Editor)"]
        AD["Администратор платформы"]
        AP["Согласующий / оператор (Approval, Chat, Forms)"]
        VI["Наблюдатель (Viewer)"]
    end

    FF["FlowForge — платформа визуальной автоматизации (enterprise-аналог n8n)"]

    subgraph external ["Внешние системы"]
        SSO["Корпоративный SSO / LDAP"]
        VAULT["Vault / KMS"]
        MSG["Telegram, SMTP/IMAP, мессенджеры"]
        LLM["LLM-провайдеры"]
        EXT["HTTP-API партнёров, S3-хранилища"]
        HW["Принтеры, USB, COM, сканеры (on-prem оборудование)"]
    end

    ED --> FF
    AD --> FF
    VI --> FF
    AP -->|"формы/чаты/согласования"| FF
    FF -->|"SSO/OAuth2/MFA"| SSO
    FF -->|"secret refs, ротация"| VAULT
    FF -->|"отправка/получение"| MSG
    FF -->|"LLM + MCP"| LLM
    FF -->|"HTTP/S3/SOAP"| EXT
    FF -->|"gRPC duplex через DeviceAgent"| HW
```

## 2. C4 Level 2 — контейнеры (13 сервисов)

Из §8 ТЗ: Clean Architecture + SOLID в каждом сервисе (`Domain → Application → Infrastructure → Api`),
CQRS, DI, ArchUnitNET в CI. На M1 допустим co-hosting в одном compose с сохранением логических контрактов.

```mermaid
flowchart LR
    subgraph client ["Клиенты"]
        UI["DevExpress/DevExtreme SPA"]
        CLI["ffctl CLI / Git sync"]
    end

    subgraph edge ["Edge"]
        GW["Gateway (YARP): auth, rate limiting"]
        CHAT["ChatGateway: чаты/формы/согласования (SignalR)"]
    end

    subgraph core ["Ядро"]
        DES["Designer: CRUD сценариев, валидация DSL, версии, окружения"]
        ORCH["Orchestrator: durable state machine, чекпойнты, resume, pause/cancel"]
        SCH["Scheduler + Polling Manager: cron, polling-курсоры"]
    end

    subgraph workers ["Workers (пулы)"]
        WIO["пул io/cpu/etl/db"]
        WLLM["пул llm"]
        WMSG["пул messaging"]
        WPKG["пул внешних пакетов"]
        SBX["Sandbox: выражения, скрипты, изоляция"]
    end

    subgraph aux ["Вспомогательные"]
        IDP["Identity: Keycloak/OpenIddict, SSO/MFA"]
        AUD["Audit/History: append-only hash-chain"]
        CRD["CredentialHub: write-only API"]
        BIN["BinaryStore: S3/FS, dedup, TTL"]
        CON["Connectors: SND/RCV/NET/MQ"]
    end

    subgraph infra ["Инфраструктура"]
        PG[("PostgreSQL HA / EF Core 10")]
        RMQ[("RabbitMQ / quorum queues")]
        RDS[("Redis / кэш/локи/сессии")]
        VDB[("Векторная БД (RAG)")]
        OBJ[("Object Storage S3/FS")]
        KMS[("Vault/KMS")]
    end

    AG["DeviceAgent (on-prem Windows): печать/USB/HID/COM/TWAIN"]

    UI --> GW
    UI -.->|SignalR| CHAT
    CLI --> GW
    GW --> DES
    GW --> ORCH
    GW --> IDP
    GW --> AUD
    GW --> CRD
    SCH --> ORCH
    ORCH <--> RMQ
    RMQ --> WIO
    RMQ --> WLLM
    RMQ --> WMSG
    RMQ --> WPKG
    RMQ --> SBX
    RMQ --> CON
    WIO --> PG
    WLLM --> PG
    WMSG --> PG
    WIO --> BIN
    WLLM --> BIN
    WMSG --> BIN
    ORCH --> PG
    CRD --> KMS
    BIN --> OBJ
    WLLM --> VDB
    WIO -->|"gRPC duplex"| AG
    TRG["Webhook/IMAP/MQTT/Forms триггеры"] --> GW
```

## 3. Таблица сервисов

| # | Сервис | Назначение | Ключевые технологии |
|---|---|---|---|
| 1 | Gateway | единый вход, auth, rate limiting | YARP |
| 2 | Designer | CRUD сценариев/композитов, валидация DSL, версии, окружения | EF Core, JSON Schema |
| 3 | Orchestrator | durable state machine, чекпойнты, resume, компенсации | PostgreSQL, Wolverine |
| 4 | Scheduler | cron-расписания + Polling Manager (курсоры без дублей) | собственный планировщик на PG |
| 5 | Workers | пулы io/cpu/etl/db/llm/messaging/внешние пакеты | Channels, Polly |
| 6 | Sandbox | изоляция выражений/скриптов/пакетов | Jint, AssemblyLoadContext |
| 7 | DeviceAgent | on-prem доступ к оборудованию | .NET 10 Windows, gRPC duplex |
| 8 | Connectors | интеграции SND/RCV/NET/MQ | — |
| 9 | Identity | SSO/MFA для входа в платформу | Keycloak/OpenIddict |
| 10 | Audit/History | неизменяемый аудит-след + журнал запусков | PostgreSQL, hash-chain |
| 11 | CredentialHub | учётные данные, write-only API | Vault/KMS |
| 12 | BinaryStore | бинарные данные, dedup/refcount/TTL | S3/FS |
| 13 | ChatGateway | чаты, формы, согласования | SignalR |

## 4. HA-топология (из §10)

- SLO: availability ≥ 99.9 %, RTO ≤ 5 мин, RPO ≤ 1 мин; нет единой точки отказа.
- Все сервисы stateless, ≥ 2 реплики; K8s liveness/readiness/startup probes, HPA (по глубине очередей), PDB, graceful shutdown.
- PostgreSQL — streaming replication + Patroni + WAL archiving; Redis — Sentinel; RabbitMQ — кластер, **quorum queues**, DLQ + реплей из UI.
- Внешние вызовы — Polly v8 (retry/CB/timeout/bulkhead); poison-сообщения → DLQ + алерт; chaos-тесты в CI.

```mermaid
flowchart LR
    subgraph k8s ["K8s кластер (2+ реплик каждого stateless-сервиса)"]
        direction TB
        A1["Gateway x2"] --- A2["Orchestrator x2"]
        A2 --- A3["Workers (HPA по queue_depth)"]
    end
    subgraph data ["Data tier (HA)"]
        PGH[("PG: Patroni primary + 2 standby")]
        RMQ3[("RabbitMQ: 3 узла, quorum queues")]
        RSEN[("Redis Sentinel x3")]
    end
    k8s --> data
```

## 5. Стек и лицензионные решения

Стек из §15: .NET 10 (LTS), C# 14, ASP.NET Core, EF Core 10, PostgreSQL, RabbitMQ, Redis,
Docker/K8s, DevExpress/DevExtreme, Serilog, OpenTelemetry, Polly, Jint.
Обоснования выборов: [ADR-0001](../adr/ADR-0001-message-bus.md) (шина),
[ADR-0002](../adr/ADR-0002-dsl-json-schema.md) (DSL),
[ADR-0003](../adr/ADR-0003-expression-engine.md) (выражения),
[ADR-0004](../adr/ADR-0004-durable-orchestration.md) (durability).
