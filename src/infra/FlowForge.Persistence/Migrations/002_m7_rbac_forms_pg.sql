-- 002_m7_rbac_forms_pg.sql — инкрементальная миграция для существующих прод-БД PostgreSQL (DB-15, §4.14).
--
-- Назначение: прод-БД, созданная до M7 (нет role_access, PR #51) и/или до follow-up D
-- (нет form_tickets, PR #56). Gateway стартует с EnsureCreated, который полную схему
-- создаёт только в пустой БД — новые таблицы в существующую базу он не добавляет:
-- сторы деградируют (ADR-0009) — RoleAccessStore → дефолты в памяти (storage=fallback),
-- DbFormTicketStore → in-memory (formsStorage=fallback, видно в /api/v1/admin/settings).
-- После применения этого скрипта persist-режим восстанавливается (storage=db).
--
-- Идемпотентен: каждый DDL-стейтмент под IF NOT EXISTS — повторный запуск безопасен
-- (в т.ч. на свежей БД после EnsureCreated: все стейтменты пропустятся).
-- Тела таблиц байт-в-байт совпадают с артефактом 001_initial_pg.sql и дрифт-гвардятся
-- тестом MigrationTests.Migration_002_pg_matches_artifact_and_is_idempotent.
--
-- Применение (варианты — подробно в Migrations/README.md):
--   1) psql "$FLOWFORGE_DATABASE_URL" -f src/infra/FlowForge.Persistence/Migrations/002_m7_rbac_forms_pg.sql
--   2) блок DB.DbMigration (DB-15, §4.14): скопировать скрипты в папку хранилища (scriptsFolder),
--      dryRun=true покажет pending; применение пишет журнал schema_migrations.
--
-- После применения: рестарт Gateway (DbFormTicketStore фиксирует fallback до рестарта);
-- RoleAccessStore восстановится сам (TTL кеша 30 c / опрос эпохи 5 c, ADR-0009), при пустой
-- role_access первый старт засеет дефолтные политики §13 (SeedDefaults). Сид политик
-- SQL-скриптом не делается — Gateway остаётся единственным писателем role_access (ADR-0008).
--
-- Данных миграция не переносит: обе таблицы новые, строк в них до миграции быть не могло.
--
-- Конвенция следующих миграций: при изменении модели — перегенерировать 001
-- (FF_GEN_SCHEMA=1) и добавить 00N-инкремент для существующих БД (идемпотентно);
-- детали — Migrations/README.md.

CREATE TABLE IF NOT EXISTS role_access (
    "TenantId" text NOT NULL,
    "Role" character varying(64) NOT NULL,
    "PolicyJson" character varying(65536) NOT NULL,
    "UpdatedBy" text NOT NULL,
    "UpdatedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_role_access" PRIMARY KEY ("TenantId", "Role")
);

CREATE TABLE IF NOT EXISTS form_tickets (
    "Token" character varying(64) NOT NULL,
    "TenantId" text NOT NULL,
    "WorkflowId" text NOT NULL,
    "RunId" text,
    "NodeId" text NOT NULL,
    "EventKey" text NOT NULL,
    "Kind" text NOT NULL,
    "Title" text NOT NULL,
    "FieldsJson" text NOT NULL,
    "OptionsJson" text NOT NULL,
    "Quorum" integer NOT NULL,
    "DecisionsJson" text NOT NULL,
    "Used" boolean NOT NULL,
    "ExpiresAt" timestamp with time zone NOT NULL,
    "IssuedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_form_tickets" PRIMARY KEY ("Token")
);

CREATE INDEX IF NOT EXISTS "IX_form_tickets_ExpiresAt" ON form_tickets ("ExpiresAt");
CREATE INDEX IF NOT EXISTS "IX_form_tickets_RunId" ON form_tickets ("RunId");
