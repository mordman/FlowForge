# ADR-0001: Шина сообщений — Wolverine вместо MassTransit

- Статус: принято (M0), пересмотр — при старте M1 PoC
- Дата: 2026-12-15
- Затрагивает: Orchestrator, Workers, Scheduler, Connectors

## Контекст

Требования (промпт v3.2 §8, §9): шина на RabbitMQ (quorum queues), outbox/inbox с идемпотентными консьюмерами, заголовки сообщений (messageId, correlationId, traceparent, idempotencyKey, tenantId, runId, blockId, schemaVersion), durable-доставка, кластеризация.

Кандидаты:

| Критерий | MassTransit v9 | Wolverine (JasperFx) |
|---|---|---|
| Лицензия | **коммерческая** (v9, Massient Inc., лицензионный ключ; бесплатна для non-commercial/OSS) | **MIT** — без ограничений для enterprise |
| Durable messaging | outbox, scheduling, sagas | встроенный durable local queue + outbox, интеграция с PostgreSQL |
| RabbitMQ | зрелая поддержка | топология, консьюмеры |
| Saga / state machine | зрелая (саги, routing slips) | middleware-модель, «durable messaging» через БД |
| Поддержка/комьюнити | широкая, 15 лет истории | активная разработка JasperFx |

Лицензионные факты (проверено 2026-12-15): MassTransit v9 перешёл на коммерческую модель (Massient); ядро v8 остаётся Apache-2.0. Wolverine — MIT.

## Решение

**Wolverine (MIT)** — как шина FlowForge.

Обоснование:
1. Enterprise-продукт без лицензионных выплат и юридических проверок на старте.
2. Durability поверх PostgreSQL уже нужна нам для Run/чекпойнтов — Wolverine durable-очереди на том же PG снижают число зависимостей.
3. Конвейер middleware (§12) ортогонален выбору шины — абстракция `IBlockMiddleware` не зависит от транспорта.

Fallback: при проблемах производительности/зрелости на PoC M1 — MassTransit v8 (Apache-2.0, последний некоммерческий релиз) с фиксацией версии и патчами безопасности.

## Последствия

- Архитектурный тест: заголовки сообщений, из §9 обязательны независимо от выбранной шины.
- Обновить это ADR по результатам M1 PoC: производительность quorum queues, DLQ replay, идемпотентность inbox.
- Квorum-очереди — обязательный артефакт тестовой среды (Testcontainers).
