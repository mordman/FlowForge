# M0 · Sequence — исполнение блока

## Нормальный путь (webhook → ответ)

```mermaid
sequenceDiagram
    autonumber
    participant C as Клиент
    participant GW as Gateway
    participant ORCH as Orchestrator
    participant PG as PostgreSQL
    participant Q as RabbitMQ
    participant W as Worker (конвейер)
    participant B as Блок (IBlock)
    participant S as UI (SignalR)

    C->>GW: POST /webhooks/{route} (HMAC)
    GW->>ORCH: trigger outbox
    ORCH->>PG: INSERT run(status=running) + checkpoint #0
    ORCH->>Q: publish BlockTask (headers: traceparent, idempotencyKey, runId, blockId)
    Q->>W: consume (inbox dedup)
    Note over W: конвейер 10 middleware (ADR-0004, §12):
    Note over W: 1 Correlation · 2 LoggingMetrics · 3 Validation
    Note over W: 4 RateLimit · 5 Bulkhead · 6 CircuitBreaker
    Note over W: 7 Timeout · 8 Retry · 9 Checkpointing · 10 IdempotencyStore
    W->>B: ExecuteAsync(ctx, ct)
    B-->>W: BlockResult (порты: main/error/...)
    W->>PG: checkpoint result + outbox событий
    W->>S: block.completed (SignalR)
    ORCH->>S: run.completed
    C-->>GW: HTTP-ответ (responseMode)
```

## Crash → resume без дублей

```mermaid
sequenceDiagram
    autonumber
    participant ORCH as Orchestrator (новый под)
    participant PG as PostgreSQL
    participant Q as RabbitMQ
    participant W as Worker
    participant EXT as Внешняя система

    Note over PG: под упал после сайд-эффекта EXT,
    Note over PG: но до записи чекпойнта блока N
    ORCH->>PG: SELECT run, checkpoints, effect_journal
    alt блок N: effect=succeeded
        ORCH->>PG: читать сохранённый результат из effect_journal
        Note over ORCH: дубль эффекта исключён (reconcile по externalId)
    else блок N: effect=started (intent записан)
        ORCH->>EXT: reconcile по externalId / idempotencyKey
        ORCH->>PG: дописать outcome в effect_journal
    else блока N нет вообще
        ORCH->>Q: переиздать BlockTask
    end
    ORCH->>Q: перепланировать только незафиксированные блоки
    Q->>W: BlockTask (idempotencyKey без attempt)
    W-->>ORCH: результат → чекпойнт → run продолжается
```

## Инварианты

1. Чекпойнт пишется только после commit эффекта (externalId зафиксирован).
2. `idempotencyKey` стабилен и НЕ включает attempt.
3. Паблик/консьюм идёт через outbox/inbox + дедупликацию messageId.
4. `traceparent` (W3C) проходит через HTTP → RabbitMQ headers → Worker → DeviceAgent (автотест сквозного traceId).
5. Очередь консьюмера — idempotent; DLQ replay — только с правом и аудитом.
