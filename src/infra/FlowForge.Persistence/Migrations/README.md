# Migrations — схема FlowForge (PostgreSQL, DB-15 §4.14)

Gateway при старте создаёт схему через `Database.EnsureCreated` (M1): полную схему —
только в **пустой** БД; в существующую базу новые таблицы он не добавляет. Для существующих
прод-БД применяются инкрементальные скрипты из этого каталога (напрямую psql или блок
`DB.DbMigration` — DB-15, §4.14).

## Состав

| Скрипт | Для кого | Что содержит |
|---|---|---|
| `001_initial_pg.sql` | артефакт-эталон полного DDL (20 таблиц) | дрифт-гвардится тестом `Pg_schema_artifact_matches_model` (PersistenceTests); перегенерируется `FF_GEN_SCHEMA=1` при изменении модели; вручную к существующей БД не применять |
| `002_m7_rbac_forms_pg.sql` | БД, созданная до M7 (PR #51) и/или до follow-up D (PR #56) | `role_access` (M7 §13) + `form_tickets` (M6 §4.16, ADR-0009) + индексы `IX_form_tickets_*`; идемпотентен — каждый DDL под IF NOT EXISTS |
| `003_effect_journal_result_pg.sql` | БД, созданная до B4-полного (аудит 2026-12-29) | `effect_journal."ResultJson"` — outbox-payload результата блока (reconcile при resume); идемпотентен — `ADD COLUMN IF NOT EXISTS` |

## Применение к существующей прод-БД

1. Проверить, каких таблиц/колонок не хватает:

       SELECT table_name FROM information_schema.tables
       WHERE table_schema = 'public' AND table_name IN ('role_access', 'form_tickets');
       SELECT column_name FROM information_schema.columns
       WHERE table_schema = 'public' AND table_name = 'effect_journal' AND column_name = 'ResultJson';

2. Применить (идемпотентно — повтор безопасен):

       psql "$FLOWFORGE_DATABASE_URL" \
         -f src/infra/FlowForge.Persistence/Migrations/002_m7_rbac_forms_pg.sql \
         -f src/infra/FlowForge.Persistence/Migrations/003_effect_journal_result_pg.sql

   Либо блоком `DB.DbMigration` (DB-15, §4.14): скопировать скрипты в папку хранилища
   (`scriptsFolder`), сначала `dryRun: true` — увидит pending; применение пишет журнал
   `schema_migrations` (повтор через блок не выполнится).

3. После применения:
   - **рестарт Gateway** — `DbFormTicketStore` фиксирует fallback до рестарта (легаси-режим
     кешируется), `RoleAccessStore` восстановится сам (TTL кеша 30 c / опрос эпохи 5 c,
     ADR-0009), но рестарт быстрее и единообразнее; 003 рестарта не требует (см. ниже);
   - при пустой `role_access` первый старт после миграции засеет дефолтные политики §13
     (`SeedDefaults`). Сид данных SQL-скриптом не делается — Gateway остаётся единственным
     писателем `role_access` (ADR-0008);
   - проверить: `GET /api/v1/admin/roles` → `storage: "db"` (было `fallback`);
     `GET /api/v1/admin/settings` → `formsStorage: "db"` (было `fallback`).

Данных миграция не переносит: обе таблицы новые, строк в них до миграции быть не могло.

## Конвенция следующих миграций

Изменение модели, затрагивающее схему:

1. перегенерировать `001_initial_pg.sql` (`FF_GEN_SCHEMA=1` — тест-дрифт-гвард подхватит);
2. добавить `NNN_<имя>_pg.sql` с диффом для существующих БД — идемпотентно
   (`IF NOT EXISTS` / `ADD COLUMN IF NOT EXISTS`);
3. осознанно обновить тесты дрифт-гварда (`FlowForgeDbContext.TableCount`,
   `MigrationTests.Migration_002_...` — сравнение тел с актуальным артефактом) — как это
   делалось при росте 19→20 таблиц (PR #56).

SQLite — тестовый провайдер: `EnsureCreated` в тестах создаёт полную схему, миграции
не нужны (прод-провайдер — PostgreSQL).
