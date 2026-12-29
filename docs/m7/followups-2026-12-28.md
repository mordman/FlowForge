# Follow-up D (очередь M7): формы в БД + инвалидация кеша политик — 2026-12-28

Закрывает два пункта очереди из `docs/m7/README.md` («Осталось, вне M7»): формы в БД (M6)
и pub/sub-инвалидацию кеша политик (M7+). Решения зафиксированы в **ADR-0009**, поставка — PR #56.

## 1. Тикеты форм/согласований — persist (M6, §4.16)

- `form_tickets` — 20-я таблица схемы (Token PK varchar(64), TenantId, workflow/run/node/
  eventKey, kind, FieldsJson/OptionsJson/DecisionsJson TEXT, quorum, Used, ExpiresAt+индекс,
  IssuedAt); `TableCount` 19→20, `Migrations/001_initial_pg.sql` перегенерирован —
  drift-guard зелёный на обоих провайдерах.
- `DbFormTicketStore` (FlowForge.Persistence, паттерн DbCredentialHub): single-use consume и
  quorum-накопление атомарны per-процесс (семафор); зачистка истёкших тикетов — при выдаче
  (§4.16 TTL 24 ч); подпись не хранится — пересчитывается из `FlowForge:FormsSecret` при
  чтении (ротация секрета не оставляет мёртвых строк).
- Деградация: легаси-БД без form_tickets → in-memory (StorageMode=fallback, виден в
  `/admin/settings` → `formsStorage`) — как RoleAccessStore для role_access; поведение
  M0–M6 не ломается.
- Эндпоинт `POST /approvals/{token}` после голосования перечитывает тикет: DB-сторы
  возвращают снимки (InMemory мутировал общий список) — иначе кворум считался бы по
  устаревшему снимку. Движок не изменён: INT.ApprovalRequest ищет активную карточку
  `FindAsync(runId, eventKey)`.

## 2. Pub/sub-инвалидация кеша политик (M7+, §13)

- Эпоха политик = MAX(UpdatedAt) по role_access тенанта — меняется любым писателем
  (любая реплика, прямой SQL). `RoleAccessStore.SyncIfChangedAsync()` сбрасывает кеш
  при смене эпохи.
- `RoleAccessCacheInvalidator` (BackgroundService в Gateway): опрос
  `Rbac:PolicyCachePollSeconds` (дефолт 5 c; 0 — выкл); TTL 30 c (follow-up B/M5)
  остаётся страховкой; сброс логируется с причиной.
- Сходимость реплик ≤5 c (было ≤30 c). LISTEN/NOTIFY и Redis pub/sub — альтернативы в
  ADR-0009 (не введены).
- Диагностика: `/admin/settings` → `rbacCachePollSeconds`, `formsStorage`.

## Тесты

- PersistenceTests: roundtrip+single-use+FindAsync-после-consume; quorum-накопление с
  отказом дубля голосующего; fallback на легаси-схеме (DROP TABLE form_tickets);
  зачистка истёкших; схема 20 таблиц/оба провайдера.
- RbacAdminTests: кросс-реплика (две реплики на одной SQLite-БД): B не видит запись A
  (TTL-кеш), SyncIfChangedAsync() → true, политики видны; повторная сверка — false.
- FormsApiTests: карточка согласования ищется через IFormTicketStore из DI
  (DbFormTicketStore — persist).

## Чек-лист приёмки follow-up

- [x] Схема: 20 таблиц оба провайдера; артефакт PG-схемы синхронен модели (drift-guard)
- [x] Single-use/quorum семантика сохранена; дубль голосующего — 409-семантика (InvalidOperationException)
- [x] Легаси-БД без form_tickets: деградация in-memory, поведение M0–M6 не меняется
- [x] Кеш политик: запись на узле A видна узлу B ≤5 c (эпоха); TTL 30 c — страховка
- [x] ADR-0009 написан и соответствует коду; индекс ADR дополнен (включая пропавший ADR-0008)
- [x] Миграционные SQL-скрипты для существующих прод-БД (EnsureCreated новых таблиц не
      добавляет) — поставлено 2026-12-29 (PR #57): Migrations/002_m7_rbac_forms_pg.sql +
      Migrations/README.md; отчёт — db15-migrations-2026-12-29.md

## Допущения

- Гонка consume/append между узлами допускается (как в InMemory): Used-флаг в строке,
  решения идемпотентны по «by»; кворум-подсчёт на узле-писателе.
- 5 c — дефолт опроса; для больших кластеров — увеличить интервал или ввести брокер
  (Альтернативы ADR-0009).
- `/admin/settings` расширен полями `rbacCachePollSeconds`/`formsStorage` — admin/client
  (React) дополнительные поля отображает нейтрально, правок клиента не требует.
