# ADR-0004 — Durable-оркестрация: собственная state machine на PostgreSQL

- **Статус:** принято (M0)
- **Дата:** 2026-12-15

## Контекст

ТЗ §9: durable state machine с чекпойнтами после каждого блока, resume без дублей эффектов,
pause/resume/cancel, идемпотентность, EffectJournal, outbox/inbox. Продукт — enterprise on-prem
(§15), без облачной привязки; уже обязательны PostgreSQL HA (Patroni) и RabbitMQ.

## Решение

Реализовать durable-оркестратор **самостояственно на PostgreSQL**:

- состояние Run — таблица `runs` + `block_runs`, переходы — транзакционно;
- чекпойнт после каждого успешного блока (§9: «после результата и commit эффекта»);
- idempotency store (`idempotency_keys`: pending/succeeded/failed, TTL ≥ retention) —
  ключ не включает attempt;
- EffectJournal (`effect_journal`: intent до эффекта, externalId после) + reconcile при resume;
- распределённые локи — PG advisory locks (M5: K8s Lease при необходимости);
- тайм-ауты — linked CTS; backpressure — Channels.

## Альтернативы

| Вариант | Почему нет |
|---|---|
| Temporal/Cadence | отдельная инфраструктура (кластер+БД), лицензия MIT у Temporal, но операционная нагрузка и vendor-контроль против on-prem-политики |
| Durable Task / Azure Durable Functions | привязка к Azure |
| Dapr Workflows | actor-модель избыточна, инфраструктура sidecar целиком |

## Последствия

(+) Никакой лишней инфраструктуры — PG уже HA; (+) полный контроль RPO/RTO и семантики чекпойнтов;
(+) журнал запусков = «SSISDB-опыт» (Audit/History) читается из тех же таблиц.
(−) Своя ответственность за корректность: закрываем chaos-тестами «kill pod → resume без дублей»
(§16 Chaos) и тестом «crash между эффектом и чекпойнтом» (§18.30).
