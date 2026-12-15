# M0 · State machines

## Run (Запуск)

```mermaid
stateDiagram-v2
    direction LR
    [*] --> created: триггер принят
    created --> running: ресурсы выделены
    running --> waiting: блок ждёт внешнее событие
    waiting --> running: событие/сигнал
    running --> paused: pause (админ/API)
    paused --> running: resume
    paused --> cancelled: cancel
    running --> cancelled: cancel / executionTimeoutMs
    running --> failed: onError=stopWorkflow после retry
    running --> succeeded: все блоки done + фиксация финального чекпойнта
    failed --> running: retry-from-node (перезапуск с узла, чекпойнты сохранены)
    succeeded --> [*]
    failed --> [*]
    cancelled --> [*]
```

## Node (Блок) внутри Run

```mermaid
stateDiagram-v2
    direction LR
    [*] --> pending: партия прибыла
    pending --> scheduled: воркер выбран
    scheduled --> running: конвейер запущен
    running --> retrying: retry политика
    retrying --> running: backoff истёк
    running --> succeeded: результат + чекпойнт
    running --> failed: retry исчерпан → политика onError
    pending --> skipped: ветка неактивна / waiting timeout
    scheduled --> cancelled: cancel Run / timeout
    running --> skipped: executeOnce, не первый item
    succeeded --> [*]
    failed --> [*]
    skipped --> [*]
    cancelled --> [*]
```

## Правила переходов (орchestrator)

| Переход | Условие | Сторонние эффекты |
|---|---|---|
| running → waiting | блок: WaitEvent/Approval/Chat/Timer | release контекста из памяти, состояние в PG, таймерleases в Redis |
| waiting → running | внешний сигнал с токеном | восстановление контекста, перевод фокуса на блок |
| running → failed | onError=stopWorkflow, retry исчерпан | onFailure-рёбра, error workflow, аудит-запись с кодом ошибки |
| failed → running | retry-from-node | идемпотентность: успех из effect_journal не переисполняется |
| running → cancelled | cancel / linked CTS / timeout | кооперативная отмена воркера, компенсации при надобности |
| created → running | готовность PG/RMQ | initial checkpoint, emits run.started (SignalR) |

## Idempotency store

```
key | status(pending|succeeded|failed) | result_ref | external_id | created_at | expires_at
```
- TTL ≥ retention запусков.
- pending → reconcile/lock; succeeded → вернуть сохранённый результат; failed → retry по политике.
