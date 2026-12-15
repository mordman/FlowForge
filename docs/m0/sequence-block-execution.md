# M0 — Sequence: исполнение блока через конвейер 10 middleware

> **EN:** End-to-end sequence of a single block execution: trigger → orchestrator → queue →
> worker → 10-stage middleware pipeline (§12 order) → block business logic → external side effect →
> checkpoint → run events to UI. Retry/timeout/idempotency semantics included.

## Диаграмма

Порядок конвейера строго из §12: CorrelationLogging → MetricsTracing → Audit → Permission →
Validation → IdempotencyCache → Timeout → Resilience → EffectJournalOutbox → Checkpoint.

```mermaid
sequenceDiagram
    autonumber
    participant T as Триггер (Cron/Webhook/Polling)
    participant O as Orchestrator
    participant Q as RabbitMQ (quorum)
    participant W as Worker (пул io/etl/db)
    participant P as Конвейер 10 middleware
    participant B as Блок (бизнес-логика)
    participant E as Внешняя система (API/БД/печать)
    participant S as PostgreSQL (run/blocks/checkpoints)
    participant U as UI / SignalR /hubs/runs

    T->>O: запуск Сценария (workflowId, версия, runId)
    O->>S: runs: created → scheduled, исходные items
    O->>Q: publish block-task (headers: messageId, correlationId, traceparent, idempotencyKey, tenantId, runId, blockId)
    Q-->>W: consume (inbox dedup по messageId)

    rect rgb(235, 245, 255)
        note over W,P: Конвейер §12 — сквозная функциональность, в блоке только бизнес-логика
        W->>P: InvokeAsync(ctx)
        P->>P: 1 CorrelationLogging: scopes, correlationId/traceId
        P->>P: 2 MetricsTracing: span «block {type}», старт таймера
        P->>P: 3 Audit: подготовка audit-записи (outcome на любом выходе)
        P->>P: 4 Permission: RBAC / проект / credential-use
        P->>P: 5 Validation: JSON Schema входов и конфига блока
        P->>P: 6 IdempotencyCache: ключ idempotencyKey<br/>succeeded → short-circuit сохранённым результатом
        P->>P: 7 Timeout: linked CTS (total timeout)
        P->>P: 8 Resilience: Polly retry/CB/throttle/bulkhead<br/>(per-attempt логи/метрики/spans)
        P->>P: 9 EffectJournalOutbox: intent ДО эффекта
        P->>B: ExecuteAsync(BlockContext, ct)
        B->>E: сайд-эффект (HTTP/SQL/печать…)
        E-->>B: результат, externalId
        B-->>P: BlockResult(порты: {port: items})
        P->>P: 9 EffectJournal: externalId ПОСЛЕ эффекта + outbox
        P->>P: 10 Checkpoint: persist результата после commit эффекта
    end

    alt блок упал после политик
        P->>P: 3 Audit: outcome=failed (запись в любом случае)
        P-->>W: BlockFault(код, attempt, outcome)
        W->>Q: DLQ (poison) или error-порт блока (onError=continueErrorOutput)
        W->>U: run.failed / block.failed (SignalR)
    else успех
        W->>S: checkpoints.save, block_runs: completed
        W->>O: результат блока (outbox → inbox)
        O->>S: следующий шаг state machine, FanOut по рёбрам
        O->>U: run.started/block.completed live-статусы
    end

    note over O,S: crash между эффектом и чекпойнтом закрывается<br/>IdempotencyStore + EffectJournal reconcile по externalId
```

## Семантики ключевых шагов

| Шаг | Middleware | Что делает (M0-контракт) |
|---|---|---|
| 1 | `CorrelationLoggingMiddleware` | внешний слой: correlationId/traceId в лог-скопах, request-level лог |
| 2 | `MetricsTracingMiddleware` | внешний метрики/spans: `flowforge.block.executions`, `block.duration`, span `block {type}` |
| 3 | `AuditMiddleware` | аудит success/failure/denial на любом выходе конвейера |
| 4 | `PermissionMiddleware` | RBAC, проектные роли, разрешение на использование credential |
| 5 | `ValidationMiddleware` | JSON Schema входов/конфига блока до бизнес-логики |
| 6 | `IdempotencyCacheMiddleware` | idempotencyKey: succeeded → вернуть сохранённый результат (short-circuit) |
| 7 | `TimeoutMiddleware` | total timeout через linked CTS; per-attempt согласован с Resilience |
| 8 | `ResilienceMiddleware` | Polly v8: retry/CB/throttle/bulkhead; per-attempt логи/метрики/scopes |
| 9 | `EffectJournalOutboxMiddleware` | `intent` до сайд-эффекта, `externalId` после; outbox для downstream |
| 10 | `CheckpointMiddleware` | persist результата после успешного commit эффекта |

Код конвейера и порядок регистрации: [`src/sdk/FlowForge.Blocks.Sdk`](../../src/sdk/FlowForge.Blocks.Sdk/),
тест порядка — [`tests/FlowForge.Core.Tests/PipelineOrderTests.cs`](../../tests/FlowForge.Core.Tests/PipelineOrderTests.cs).
Порядок покрыт тестом и не может быть изменён без ADR (§18.6).
