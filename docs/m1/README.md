# M1 — Ядро parity (issue #4, milestone M1)

Скоуп этапа — Приложение А ТЗ: **45 блоков L2**, выражения, Orchestrator durable,
редактор MVP, триггеры, CredentialHub/BinaryStore basic, 3 эталонных сценария.

## План срезами (§20.2: этап = ветка = PR)

| Срез | Состав | Статус |
|---|---|---|
| **M1.1** | Движок выражений (Jint, песочница §2, 81 тест) + 23 блока (ETL-9, FLW-9, VAR-2, SCR-2, OPS-1) + runtime-реестр + `CUSTOM.InnValidator` + гайд | ✅ PR #6 |
| **M1.2** | 15 инфра-блоков (FS-5, ZIP-2, NET-01, SND-2, RCV-08, DB-4) + Storage (root-jail, sha256-дедуп, TTL-GC) + Credentials (write-only, AES-GCM) + канарейки §16 | ✅ PR #7 |
| **M1.3a** | **Движок графа** `FlowForge.GraphEngine`: DSL→DAG, планирование Batch, activation any/all, itemMode, onError, контейнеры (**FLW-05/07/08/09/10/11**) + **TIM-01** → **45/45 блоков L2**; durable Run (cancel/pause/resume, chaos); $params/$('Узел') | ✅ PR #8–#9 |
| **M1.3b** | **`FlowForge.Persistence`** (EF Core 10, dual-provider Npgsql/SQLite): **18 таблиц** (tenants/users/projects/workflows/versions/runs/run_events/block_results/checkpoints/idempotency/effect_journal/credentials/binaries/webhook_routes/schedules/variables/tags/audit_log), RunState↔строки маппер, DbRunStore/DbWorkflowRepository/DbCheckpointStore/DbIdempotencyStore/DbEffectJournal/DbCredentialHub (AES-GCM, write-only, per-tenant)/DbBinaryStore (байты на диске, в БД — refs §1.3)/DbAuditSink; `Migrations/001_initial_pg.sql` + drift-guard; **durable resume через границы экземпляров движка** | ✅ PR #10 |
| **M1.3c** | **FlowForge.Gateway** (co-host §8): REST **/api/v1 — 14 эндпоинтов** (blocks, projects×2, workflows×5 с версиями и активацией, runs×4 старт/статус/cancel/resume, credentials×2 write-only); **SignalR /hubs/runs** (группы run-{id}, события block.started/completed + run.\*); **Scheduler TIM-01** (Cronos, тик 1 с → p95 ≤ 5 с, misfire catchUpOne/fireAndProceed/skip, overlap skip/allow); **onCompletion/expression-рёбра** движка (§5.1) | ✅ PR #11 |
| **M1.4** | **Гейт M1 закрыт (§18.16)**: **3 эталонных сценария e2e** — (а) ежедневный ETL счетов (cron→ReadCsv→Filter→ForEach→SplitOut→Limit→WriteCsv→Telegram + error-ветка), (б) обработчик ошибок (ErrorTrigger→EmailSend→AuditEvent), (в) кастомный блок InnValidator (valid/invalid порты + лог отклонённых) — все исполняются движком на реальных блоках L2 с мок-портами (HTTP/SMTP/файлы); **редактор MVP** (self-contained SVG-канвас: тулбокс из каталога, drag&drop, связи, конфиг, импорт/экспорт DSL, сохранение, запуск, бейджи статусов; ADR-0005); OPS-02 AuditEvent; ReadCsv/WriteCsv path-режимы (IFileStorage); DSL эталонов выровнен с L2-констрактами | ✅ PR #12 |

## Изоляция тенантов (M1.3b)

Каждая строка несёт `TenantId`; запросы сервисов фильтруют тенанта (credentials/binary —
составной PK `(TenantId, Id)`, binary-рефы вида `bin://{tenant}/{sha256}`). Кросс-тенантный
доступ к кредам/binary — `KeyNotFoundException` (тесты). Пер-тенантные хосты сервисов — M1.3c.

## Схема и миграции

- Модель: `FlowForgeDbContext` (18 DbSet, snake_case таблицы, JSON в TEXT, байты вне БД).
- Артефакт: `Migrations/001_initial_pg.sql` = `GenerateCreateScript()` Npgsql (без живого
  подключения); тест-drift-guard сверяет артефакт с моделью. Версионные миграции — блок
  DB-15 DbMigration (M2); в M1 применяется EnsureCreated/скрипт.
- Версионирование `Microsoft.Extensions.DependencyInjection.Abstractions` — 10.0.1 (NU1605).
