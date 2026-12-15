# ADR-0004: Durable-оркестрация — собственная state machine на PostgreSQL

- Статус: принято (M0)
- Дата: 2026-12-15
- Затрагивает: Orchestrator, Run/Node state machines, idempotency store, EffectJournal

## Контекст

Требования (§1, §9, §10): durable state machine в PostgreSQL: чекпойнт после каждого блока, возобновление с места сбоя без дублей эффектов, pause/resume/cancel, linked CTS, приоритеты, таймауты, идемпотентность, EffectJournal (intent → externalId → reconcile), outbox/inbox, backpressure. Критично: семантика чекпойнтов уровня SSIS, идемпотентность блока НЕ включает attempt.

Кандидаты: собственная реализация на PG (таблицы runs, block_runs, checkpoints, idempotency_keys, effect_journal, outbox/inbox), Wolverine durable messaging (как каркас доставки, но не как state machine), Dapr workflow, Temporal/Cadence.

## Решение

**Собственная durable state machine на PostgreSQL** (состояния Run/Node из docs/m0/run-state-machine.md).

Причины:
1. **Контроль SSIS-семантики**: идемпотентность блока, компенсации, retry-from-node, порты/ветвления — доменные понятия FlowForge; внешние workflow-движки (Temporal) навязывают свою модель.
2. **Меньше зависимостей**: PG уже основное хранилище; RabbitMQ — шина; связка Temporal/Dapr добавила бы серверную инфраструктуру.
3. **Прозрачность**: состояние Run доступно SQL-запросами для UI/аудита (аналог SSISDB).

Обязательные механизмы (M1):
- checkpoint после успешного commit эффекта; crash между эффектом и чекпойнтом закрывается идемпотентностью/reconcile по externalId;
- идемпотентность: ключ стабильный, TTL ≥ retention запусков;
- транзакции + advisory locks (pg_advisory) для распределённых локов;
- outbox/inbox + идемпотентные консьюмеры (inbox dedup TTL ≥ retention).

Риски и мигтигация: объём кода durable-логики — покрыт chaos-тестами (kill -9 → resume без дублей, обязательный критерий M1); производительность — разнесение таблиц по времени, секционирование при M5.

## Последствия

- RabbitMQ (ADR-0001 Wolverine) — доставка задач блоков, а не хранение состояния.
- Redis — кэш/локи/сессии/таймеры; PostgreSQL — источник истины.
- Все переходы состояний Run/Node из state machine-диаграммы — в таблице `runs/block_runs` (enum + CHECK-ограничения).
- Отказ от Temporal/Dapr — зафиксирован здесь; пересмотр — только при провале SLA оркестратора (p95 ≤ 50 мс на шаг).
