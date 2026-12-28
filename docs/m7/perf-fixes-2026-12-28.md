# Follow-up B (производительность) — реализация — 2026-12-28

PR закрывает блок B плана исправлений из `docs/m7/code-review-2026-12-28.md` (ревью M7, пункт 2):
**M1–M5**. Блок A (безопасность: H2/H3/H4/M8/M9) — PR #53; критические C1/C2 и H1 — PR #52 (в main).

Стек: ветка `fix/m7-perf-followup` поверх `fix/m7-security-followup` — **мержить после PR #53**.

## Что изменилось

| # | Находка | Исправление |
|---|---|---|
| M1 | вебхук-запуск `Task.Run(() => executor.ExecuteAsync(...))` без try/catch — UnobservedTaskException | try/catch (паритет с остальными тремя сайтами запуска) |
| M2 | lastNode-режим вебхуков: busy-poll 100 мс × 300 итераций (до 30 c) с `store.GetAsync` (полная загрузка состояния из БД) на каждой | `RunCompletionWaiter` (новый файл): регистрация до старта → `BroadcastingRunStore` будит ждущего при терминальном сейве (Succeeded/Failed/Cancelled) → `await completion.Task.WaitAsync(30 c)`. Ответ API не изменился |
| M3 | `/runs`: `ListAsync` — полная выборка всех run + `RunStateMapper.LoadAsync` на каждый (N+1 тяжёлых загрузок JSON узлов/событий), потом фильтрация/пагинация в памяти | Новый контракт `IRunStore.PageAsync(skip, take, workflowId, status, tenantId, userId)` → `RunPage(Total, Items[RunRow])`: один SQL-запрос с ORDER BY/Skip/Take + счётчики узлов вторым GROUP BY-запросом. Реализован в Db/InMemory/Broadcasting. Фильтры H3 (тенант/UserId) уходят в SQL |
| M4 | `ListWebhookRoutesAsync` перечитывал все сценарии и узлы на каждый вебхук и на GET /webhooks | `WebhookRouteCache` (новый файл): TTL 5 c + явная `Invalidate()` во всех шести эндпоинтах сохранения сценариев (POST/PUT /workflows, import, sync/import, instantiate, activate) |
| M5 | `RoleAccessStore` — per-process кеш навсегда: при нескольких репликах Gateway политика обновляется только на узле, обработавшем admin-запрос (RBAC расходится) | TTL кеша 30 c (расхождение реплик ≤30 c); pub/sub-инвалидация — M7+ |

## Поведение API

Формы ответов не менялись: `GET /runs` — `{total, page, pageSize, items}` (поля сводок прежние, включая nodesTotal/nodesSucceeded/nodesFailed — из GROUP BY по `block_results`); вебхук lastNode — прежний JSON (`runId, mode, test, status, output`); таймаут-ответ прежний.

## Тесты

- `ClientApiTests`: новый факт `Webhook_route_cache_invalidated_on_workflow_save` — PUT сценария меняет маршрут мгновенно (инвалидация, а не TTL 5 c);
- существующие `Runs_list_filters_paging_and_summaries`, `Webhook_routes_test_and_prod_urls_start_runs`, `Webhook_lastNode_mode_waits_for_run_result` покрывают M3/M2 без изменений и прогоняются через новую реализацию (SQLite = реальный SQL-путь PageAsync).

## Осталось в плане (Follow-up C)

admin/client (React-панель), docker-compose Keycloak + realm-экспорт (роли 5 дефолтных), ADR-0008, admin/README.md, формы в БД + fail-fast секрет (M6).
