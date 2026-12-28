# ADR — Architecture Decision Records

> **EN:** Lightweight ADR log for FlowForge. Every non-trivial choice (especially library licenses,
> per §15) gets an ADR before implementation lands.

| ADR | Решение | Статус |
|---|---|---|
| [ADR-0001](ADR-0001-message-bus.md) | Шина RabbitMQ поверх **Wolverine (MIT)**, не MassTransit v9 | принято (M0) |
| [ADR-0002](ADR-0002-dsl-json-schema.md) | DSL Сценария = JSON-документ, валидируемый **JSON Schema draft 2020-12** | принято (M0) |
| [ADR-0003](ADR-0003-expression-engine.md) | Движок выражений — **Jint (BSD-2-Clause)** в песочнице | принято (M0) |
| [ADR-0004](ADR-0004-durable-orchestration.md) | Durable-оркестрация — **собственная state machine на PostgreSQL** | принято (M0) |
| [ADR-0005](ADR-0005-editor-canvas-mvp.md) | Канвас редактора — MVP на статических файлах Gateway (`/editor`) | принято (M1) |
| [ADR-0006](ADR-0006-scalar-api-reference.md) | Интерактивная документация API — **Scalar (MIT)** поверх `/openapi/v1.json` | принято (M5.4) |
| [ADR-0007](ADR-0007-client-devextreme-canvas.md) | Клиент M6 — **DevExtreme SPA с кастомным SVG-канвасом** (license-ready: ключ инжектится без правок кода) | принято (M6.1) |
| [ADR-0008](ADR-0008-adminpanel-keycloak-rbac.md) | Панель управления: Keycloak + блочный RBAC + **React-клиент с прокси** (Gateway — единственный писатель role_access) | принято (M7, follow-up C) |
| [ADR-0009](ADR-0009-forms-db-rbac-epoch.md) | Тикеты форм — **persist в form_tickets**; инвалидация RBAC-кеша между репликами — **БД-эпоха MAX(UpdatedAt)** | принято (M7, follow-up D) |

Формат: Статус / Контекст / Решение / Альтернативы / Последствия. Новые ADR нумеруются сквозно,
изменение решения = новый ADR со ссылкой на supersede.
