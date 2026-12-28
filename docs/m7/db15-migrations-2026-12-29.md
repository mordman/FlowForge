# DB-15: миграционные SQL-скрипты для существующих прод-БД — 2026-12-29

Закрывает последний незакрытый пункт чек-листа follow-up D (`followups-2026-12-28.md`):
«Миграционные SQL-скрипты для существующих прод-БД (EnsureCreated новых таблиц не
добавляет) — очередь блока DB-15 (§4.14)». Поставка — PR #57.

## Что было

`Database.EnsureCreated` при старте Gateway создаёт полную схему **только в пустой БД** —
в существующую базу новые таблицы он не добавляет (Program.cs: «версионные миграции —
блок DB-15, M2»). Прод-БД:

- созданные **до M7** (PR #51) — без `role_access`: политики ролей §13 в дефолтах памяти
  (`storage=fallback`), не переживают рестарт;
- созданные **до follow-up D** (PR #56) — без `form_tickets`: карточки форм/согласований
  in-memory (`formsStorage=fallback`), рестарт Gateway терял открытые карточки.

## Что поставлено

1. **`src/infra/FlowForge.Persistence/Migrations/002_m7_rbac_forms_pg.sql`** — идемпотентный
   инкремент: `role_access` + `form_tickets` + индексы `IX_form_tickets_ExpiresAt/RunId`,
   каждый DDL под `IF NOT EXISTS` (повтор безопасен; свежая БД после EnsureCreated
   пропускает всё). Тела таблиц байт-в-байт из артефакта `001_initial_pg.sql`.
2. **`Migrations/README.md`** — применение (psql -f / блок `DB.DbMigration` DB-15 §4.14:
   `scriptsFolder`, `dryRun`, журнал `schema_migrations`), проверка после
   (`/api/v1/admin/roles` → `storage=db`; `/admin/settings` → `formsStorage=db`),
   рестарт Gateway (fallback форм фиксируется до рестарта), конвенция следующих миграций.
3. **`tests/FlowForge.Persistence.Tests/MigrationTests.cs`** (новый файл, 2 факта):
   - `Migration_002_pg_matches_artifact_and_is_idempotent` — дрифт-гвард: тела таблиц из
     002 равны телам из дрифт-гвардимого артефакта 001 (транзитивно — модели EF);
     покрытие ровно две post-M7 таблицы; незащищённых DDL нет; индексы под IF NOT EXISTS;
   - `Incremental_ddl_restores_legacy_schema_to_db_mode` — семантика: симуляция легаси-БД
     на SQLite (DROP обеих таблиц → `fallback`) → применение инкрементального DDL
     (SQLite-эквивалент 002, дважды — идемпотентность) восстанавливает `db`-режим:
     тикет roundtrip из БД, `role_access` принимает CRUD через EF.
4. Чек-лист follow-up D закрыт; `docs/m7/README.md` — состав этапа, чек-лист приёмки и
   «Допущения и ограничения» актуализированы (миграции больше не «осталось»).

## Границы (зафиксированы)

- Сид дефолтных политик §13 остаётся за Gateway (`RoleAccessStore.SeedDefaults` при пустой
  `role_access` на первом старте после миграции) — SQL-скриптом данные не сидируются:
  Gateway — единственный писатель `role_access` (ADR-0008).
- Данных миграция не переносит: обе таблицы новые, строк в них до миграции быть не могло.
- SQLite — тестовый провайдер (`EnsureCreated` в тестах), миграции — только PostgreSQL (прод).
- Схемa-дрифта нет: артефакт 001 не изменён; блок `DB.DbMigration` и конвейер §12 не тронуты.

## Чек-лист приёмки

- [x] Тела DDL 002 = артефакт 001 (тест) — схема после миграции == схема `EnsureCreated`
- [x] Идемпотентность: повторное применение на легаси-схеме (SQLite-симуляция) — без эффекта
- [x] Семантика: легаси-БД → fallback → DDL → `storage=db`, тикет-roundtrip из БД,
      CRUD `role_access` (тест)
- [x] Применение задокументировано: psql и блок `DB.DbMigration` (`Migrations/README.md`)
- [x] Существующие тесты не изменены — новый файл тестов; `PersistenceTests.cs` не тронут
- [x] CI зелёный (dotnet + admin-client + client + maui + artifacts + alerts)

## Конвенция (закреплена в Migrations/README.md)

Изменение модели, затрагивающее схему: перегенерировать `001` (`FF_GEN_SCHEMA=1`) +
добавить `00N_<имя>_pg.sql` с идемпотентным диффом + осознанно обновить тесты дрифт-гварда
(`TableCount`, `Migration_002_...`) — как при росте 19→20 таблиц (PR #56).
