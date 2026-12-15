# ADR-0002 — DSL Сценария как JSON-документ с JSON Schema draft 2020-12

- **Статус:** принято (M0)
- **Дата:** 2026-12-15

## Контекст

Сценарий FlowForge — источник истины: редактируется в UI (Designer), версонируется, хранится в Git
(§14 sync-git), валидируется при сохранении и при запуске. Нужен машиночитаемый формат со строгой
валидацией, туллингом на нескольких языках (UI/TS, сервер/C#, CI/Python) и эволюцией без ломки.

## Решение

Единый JSON-документ Сценария (см. `schemas/workflow-dsl.schema.json`):

- корень: `schemaVersion` (const "1.0"), `metadata`, `graph` — обязательны; `additionalProperties: false` на всех уровнях;
- `$defs`: metadata (semver), param, varDef (scope: run/workflowStatic/project/env), settings
  (timezone, executionTimeoutMs, webhookResponseMode, rateLimit), node (activation any/all,
  missingBranchPolicy wait/skip/empty, itemMode, onError 3 режима, policies:
  timeoutMs/retryOnFail/circuitBreaker/throttle/bulkhead, idempotencyKey, checkpoint, group-поля),
  edge (endpoint `nodeId:port`, condition), layout (visualGroups), eventHandler;
- валидация — JSON Schema **draft 2020-12** (`$defs`, `const`, `pattern`, `enum`, `default`);
- версии схемы: миграционные скрипты `schemas/migrations/` (появятся в M1 при schemaVersion 1.1);
- примеры: `schemas/examples/*.workflow.json` — обязаны проходить валидацию в CI.

## Альтернативы

| Вариант | Почему нет |
|---|---|
| YAML | нет строгой схемы из коробки, неоднозначности при слиянии в Git |
| собственный парсер DSL | дорого, без экосистемы инструментов |
| Protobuf | не редактируется человеком на канвасе, не годится для Git-diff |

## Последствия

(+) Один валидатор и в TS (Ajv), и в C# (JsonSchema.Net), и в CI (python jsonschema);
(+) `additionalProperties:false` ловит опечатки полей;
(+) JSON Schema блоков (§5.1) — тот же механизм, форма параметров DevExpress автогенерируется.
(−) Схему надо поддерживать синхронно с кодом — закрываем контрактыми тестами DSL-schema-migration (§16).
