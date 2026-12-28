# ADR-0009: Персистентность тикетов форм и инвалидация RBAC-кеша между репликами

- Статус: принято (M7, follow-up D)
- Контекст: ревью M7 (`docs/m7/code-review-2026-12-28.md`, M5/M6), ограничения ADR-0008 («Следствия»)
- Дата: 2026-12-28

## Контекст

Два задокументированных ограничения M7 (ADR-0008, раздел «Следствия»):

1. **Тикеты форм/согласований — in-memory** (`InMemoryFormTicketStore`, M2.4): рестарт Gateway
   теряет открытые карточки согласований (run остаётся Paused навсегда — тикет больше не найти),
   нет шаринга между репликами.
2. **Кеш политик ролей — per-process с TTL 30 c** (follow-up B/M5): реплика, обработавшая
   admin-запрос, обновила политики; остальные реплики живут с расхождением до 30 c.
   Pub/sub-инвалидация отложена «на M7+».

Оба пункта — очередь из отчёта этапа (`docs/m7/README.md`, «Осталось, вне M7»).

## Решение

### 1. form_tickets + DbFormTicketStore (M6 §4.16)

Таблица `form_tickets` — 20-я в схеме (drift-guard обновлён): Token (PK), тенант,
workflow/run/node/eventKey, kind (form|approval), FieldsJson/OptionsJson/DecisionsJson
(JSON в TEXT, §9), quorum, Used (single-use consume), ExpiresAt (TTL 24 ч, индекс —
зачистка при выдаче), IssuedAt. Реализация `DbFormTicketStore` (FlowForge.Persistence):

- паттерн DbCredentialHub — синглтон поверх `DbContextOptions`, короткие EF-операции;
- **подпись не хранится**: пересчитывается из `FlowForge:FormsSecret` при чтении —
  ротация секрета не оставляет «мёртвых» строк, VerifySignature всегда консистентен;
- single-use consume / quorum-накопление атомарны per-процесс (семафор), как в InMemory;
- **деградация**: старая БД без form_tickets → in-memory (StorageMode=fallback) —
  поведение до follow-up сохраняется, как у RoleAccessStore для role_access.

Инвариант движка сохранён: `INT.ApprovalRequest` ищет активную карточку
`FindAsync(runId, eventKey)`; эндпоинт `POST /approvals/{token}` после голосования
**перечитывает** тикет: DB-сторы возвращают снимки (InMemory мутировал общий список) —
без перечитки кворум считался бы по устаревшему снимку.

### 2. Pub/sub-инвалидация кеша политик через БД-эпоху (M7+ §13)

Не вводим брокер: **MAX(UpdatedAt) по role_access тенанта = эпоха политик**. Любой
писатель (любая реплика, прямой SQL) меняет эпоху. `RoleAccessStore.SyncIfChangedAsync()`:
эпоха изменилась → кеш сброшен; фоновый `RoleAccessCacheInvalidator` (Gateway) опрашивает
эпоху каждые `Rbac:PolicyCachePollSeconds` (дефолт 5 c; 0 — выкл, остаётся TTL 30 c).
Сходимость реплик ≤5 c вместо ≤30 c без новой зависимости. Диагностика: `/admin/settings`
отдаёт `rbacCachePollSeconds` и `formsStorage` (db|fallback).

### Альтернативы

- **PostgreSQL LISTEN/NOTIFY** — мгновенная инвалидация, но привязка к PG (dev/CI — SQLite)
  и отдельное живое соединение на реплику; кандидат на вынос в отдельный ADR при росте кластера.
- **Redis pub/sub** — новая зависимость ради одной задачи; Redis на dev-стенде уже есть,
  но контракт выходил бы за текущую итерацию.
- **Кеш в общей таблице БД** — кеш становится узким местом БД; отклонено.

## Последствия

- Схема: `TableCount` 19→20, `Migrations/001_initial_pg.sql` перегенерирован, drift-guard
  и `GenerateCreateScript` синхронны; счётчик таблиц в Description csproj актуализирован.
- Раздел «Следствия» ADR-0008 (два in-memory/TTL-ограничения) — закрыты этим ADR.
- Кросс-процессные гонки consume/append (два узла одновременно) допускаются, как и в
  InMemory: single-use — флаг Used в строке, решения идемпотентны по «by».
- Существующие прод-БД: EnsureCreated новых таблиц не добавляет — миграционные
  SQL-скрипты остаются очередью блока DB-15 (§4.14); на легаси-БД действует
  StorageMode=fallback (in-memory) — поведение M0–M6.
- Отчёт: `docs/m7/followups-2026-12-28.md` (PR #56).
