# M0 — State machine: жизненный цикл Run и триггера

> **EN:** Run lifecycle state machine (created → scheduled → running → waiting/succeeded/failed,
> pause/resume/cancel/retry-from-node) and the trigger activation lifecycle (§3, §9).

## 1. Run (Запуск)

Durable state machine в PostgreSQL: чекпойнт после каждого блока, resume с места сбоя без дублей
эффектов (idempotency store + EffectJournal), pause/resume/cancel, лимиты параллелизма.

```mermaid
stateDiagram-v2
    [*] --> created : триггер сработал / ручной запуск

    created --> scheduled : валидация DSL OK, лимиты не исчерпаны
    created --> rejected : невалидная версия / превышен maxConcurrency

    scheduled --> running : worker взял задачу (scheduling latency p95 ≤ 200 мс)

    running --> waiting : Approval/Form/Chat-узел,<br/>Sleep, WS-ответ
    waiting --> running : кворум собран / ток валиден / таймер
    waiting --> canceled : expiry → escalation

    running --> succeeded : все блоки завершились (outcome=ok)
    running --> failed : блок упал после политик<br/>(onError=stopWorkflow)
    running --> canceled : пользователь/timeout executionTimeoutMs
    running --> paused : pause (operator)
    paused --> running : resume

    failed --> retrying : retry-from-node (pin, UI)
    retrying --> running : с чекпойнта, идемпотентно

    failed --> [*] : errorWorkflow отработал (eventHandlers)
    succeeded --> [*]
    canceled --> [*]
    rejected --> [*]

    note right of running
        Чекпойнт после каждого блока:
        crash → resume с последнего чекпойнта,
        succeeded-idempotency → сохранённый результат,
        pending → reconcile, failed → retry по политике
    end note
```

## 2. Триггер (активация Сценария)

Активация/деактивация ≤ 5 с p95 (§18.18); polling без дублей после рестарта — курсор.

```mermaid
stateDiagram-v2
    [*] --> inactive : создан / деактивирован

    inactive --> activating : activate (Designer/UI, API)
    activating --> active : маршруты зарегистрированы<br/>(webhook test/prod URL раздельно),<br/>cron установлен, cursor загружен

    active --> deactivating : deactivate / версия сценария изменена
    deactivating --> inactive : маршруты сняты ≤ 5 с p95

    active --> active : fire: cron misfire catchUpOne / overlap=skip,<br/>polling: cursor вперёд (без дублей)
    active --> failed_trigger : webhook signature_invalid × N → DLQ + алерт
    failed_trigger --> active : DLQ-replay (аудит обязателен)

    note right of active
        Webhook: immediate202 / waitForResponseNode / stream
        Polling Manager: cursor per (trigger, externalId)
    end note
```

## 3. Инварианты durability (§9)

- **Чекпойнт** пишется после успешного результата и commit эффекта; crash между эффектом и
  чекпойнтом закрывается идемпотентностью/reconcile по `externalId`.
- **Idempotency store**: `key, status(pending|succeeded|failed), resultRef, externalId, createdAt, expiresAt`;
  TTL ≥ retention запусков; ключ не включает attempt.
- **EffectJournal**: intent до внешнего сайд-эффекта, externalId после; для неидемпотентных систем —
  компенсация или manual reconciliation queue.
- **Outbox/Inbox**: заголовки `messageId, correlationId, traceparent, tracestate, idempotencyKey, tenantId,
  workflowId, runId, blockId, schemaVersion`; inbox dedup TTL ≥ retention; DLQ-replay требует права и аудита.
