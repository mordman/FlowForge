# M0 · Архитектура — C4

> Уровни C4: L1 System Context → L2 Containers. Детали: `execution-sequence.md`, `run-state-machine.md`, `solution-structure.md`, ADR-0001..0004.

## L1 · System Context

```mermaid
flowchart LR
    classDef user fill:#4C6EF5,color:#fff
    classDef ext fill:#E8590C,color:#fff
    classDef sys fill:#12B886,color:#fff

    U1[Аналитик сценариев]:::user
    U2[Согласующий]:::user
    U3[Дежурный SRE]:::user

    FF[FlowForge — платформа визуальной автоматизации
    (аналог n8n, надёжность SSIS)]:::sys

    E1[Внешние API / SaaS]:::ext
    E2[LLM-провайдеры]:::ext
    E3[IdP: Keycloak / Entra]:::ext
    E4[Vault / KMS]:::ext
    E5[S3-совместимое хранилище]:::ext
    E6[Устройства on-prem: принтеры / USB / COM / сканеры]:::ext
    E7[Пользователи форм и чатов]:::user

    U1 --> FF
    U2 --> FF
    U3 --> FF
    E7 --> FF
    FF --> E1 & E2 & E3
    FF --> E4
    FF --> E5
    FF --> E6
```

## L2 · Containers (13 сервисов + инфраструктура)

```mermaid
flowchart LR
    classDef ui fill:#4C6EF5,color:#fff
    classDef svc fill:#3B82F6,color:#fff
    classDef data fill:#12B886,color:#fff
    classDef infra fill:#845EF7,color:#fff
    classDef ext fill:#E8590C,color:#fff
    classDef agent fill:#F06595,color:#fff

    subgraph FlowForge Platform
        UI[SPA-редактор
        DevExpress/DevExtreme]:::ui
        GW[Gateway
        YARP · auth · rate limit]:::svc
        DES[Designer
        CRUD сценариев · валидация DSL · версии]:::svc
        ORCH[Orchestrator
        durable state · чекпойнты · resume]:::svc
        SCH[Scheduler
        + Polling Manager]:::svc
        WRK[Workers
        пулы: io/cpu/etl/db/llm/messaging/pkg]:::svc
        SBX[Sandbox
        скрипты/пакеты изолированно]:::svc
        AG[DeviceAgent
        on-prem · gRPC duplex]:::agent
        CON[Connectors
        триггеры внешних систем]:::svc
        IDP[Identity
        Keycloak/OpenIddict · SSO/MFA]:::svc
        AUD[Audit/History
        журнал Run + hash-chain]:::svc
        CRD[CredentialHub
        write-only · OAuth2-брокер]:::svc
        BIN[BinaryStore
        S3/FS · dedup · TTL]:::svc
        CHAT[ChatGateway
        чаты/формы · SignalR]:::svc
    end

    subgraph Infrastructure
        PG[(PostgreSQL HA
        EF Core 10)]:::data
        RMQ[(RabbitMQ
        quorum queues)]:::data
        RDS[(Redis
        кэш/локи/сессии)]:::data
        VDB[(Векторная БД
        для RAG)]:::data
        VAULT[(Vault / KMS
        мастер-ключ)]:::infra
        OTL[OTel Collector →
        Tempo · Prometheus · Loki · Grafana]:::infra
    end

    HW[Принтеры / USB / COM / сканеры]:::ext
    TRG[Вебхуки / IMAP / MQTT триггеры]:::ext

    UI --> GW
    UI -.->|SignalR| CHAT
    GW --> DES & ORCH & IDP & AUD & CRD
    SCH --> ORCH
    ORCH <--> RMQ
    RMQ --> WRK & SBX
    WRK & SBX --> PG & BIN
    ORCH --> PG
    CRD --> VAULT
    WRK --> RDS
    SBX --> RDS
    WRK -- gRPC duplex --> AG
    AG --> HW
    TRG --> GW
    WRK & ORCH & CHAT -.->|OTLP| OTL
    CHAT --> RDS
```

## Ответственность контейнеров

| Сервис | Назначение | Ключевые технологии |
|---|---|---|
| Gateway | Единый вход, аутентификация запросов, rate limiting, роутинг | YARP |
| Designer | CRUD Сценариев/композитов, валидация DSL, версии, окружения, шаблоны | EF Core, JSON Schema |
| Orchestrator | Durable state machine Run: планирование графа, чекпойнты, resume, pause/cancel | PostgreSQL, Channels |
| Scheduler | Cron/interval/misfire/overlap + Polling Manager (курсор+lease+dedup) | Quartz-подобный планировщик |
| Workers | Пулы исполнения блоков (io/cpu/etl/db/llm/messaging/пакеты), конвейер middleware | RabbitMQ consumers, Polly |
| Sandbox | Изоляция скриптов и внешних пакетов (CPU/RAM/net лимиты) | контейнеры, gRPC IPC |
| DeviceAgent | on-prem агент HW-блоков: печать, USB, HID, COM, TWAIN/WIA; офлайн-буфер | .NET Windows-сервис, gRPC duplex |
| Connectors | Регистрация/снятие триггеров: вебхуки, IMAP, MQTT, подписки | outbox-консюмер |
| Identity | Вход в платформу: SSO, MFA, сессии (Keycloak/OpenIddict) | OIDC |
| Audit/History | Журнал исполнения Run (аналог SSISDB) + неизменяемый аудит (hash-chain per tenant) | PostgreSQL append-only, WORM |
| CredentialHub | Учётные данные (шифрование AES-256-GCM, ротация), OAuth2-брокер, write-only API | Vault/KMS |
| BinaryStore | BinaryRef: дедуп sha256 по тенанту, refCount, GC по TTL, signed-URL ≤ 15 мин | S3/FS |
| ChatGateway | Чат-сессии/формы/согласования: state в Redis+PG, стриминг через SignalR | SignalR, Redis |

## Ключевые решения

- **Шина**: Wolverine (MIT) vs MassTransit v9 (коммерческая) — см. ADR-0001.
- **Канвас**: DevExpress dxDiagram с критериями замены на custom canvas — см. ADR-0002.
- **Выражения**: Jint (BSD-2-Clause), песочница — см. ADR-0003.
- **Durability**: собственная state machine на PostgreSQL — см. ADR-0004.
