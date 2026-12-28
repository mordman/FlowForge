# Ревью M7 (пункт 2): находки и рекомендации — 2026-12-28

Ревью `main @ e10b5f57` (после PR #48–#51, M7: DevExtreme-клиент, MAUI, Keycloak/RBAC/AdminPanel).
Просмотрены целиком: `src/services/FlowForge.Gateway/Program.cs` (955 стр.), `RbacAdmin.cs` (464),
`admin/server/Program.cs` (194), `TestAuth.cs`, `tests/.../RbacAdminTests.cs` (286),
`.github/workflows/build.yml`, `deploy/docker-compose.yml`, `src/FlowForge.sln`, `AGENTS.md`, git-tree (551 запись).

## Критические (блокеры)

| # | Находка | Где |
|---|---|---|
| C1 | **admin/server не компилируется**: `Program.cs` использует `KeycloakAdminClient`, `KeycloakNotConfiguredException` и DI-инъекцию `KeycloakAdminClient kc` — типы не существуют в репо (0 совпадений по контент-поиску), DI-регистрации нет. AdminPanel **вне `src/FlowForge.sln`** (37 проектов + 3 solution-папки; AdminPanel и Maui отсутствуют — Maui собирается отдельным CI-шагом, AdminPanel не собирался вовсе) и CI собирает только sln → битый код слился незамеченным (PR #50/#51) | `admin/server/Program.cs:137–170` |
| C2 | **UI админ-панели отсутствует**: `admin/` содержит только `server/` — нет `admin/client` (React), нет `admin/README.md`, на который ссылается собственное сообщение об ошибке 501; `Path.Combine(..., "..", "client", "dist")` указывает на несуществующий каталог → панель не отдаёт интерфейс | `admin/` |

## Высокие (безопасность)

| # | Находка | Где |
|---|---|---|
| H1 | **SSRF / утечка токена в прокси панели**: `new HttpRequestMessage(method, path)` — если `{**path}` захватит абсолютный URI (`https://…`), `HttpClient` игнорирует `BaseAddress` и уходит на чужой хост, а `Authorization: Bearer <access_token>` пользователя уезжает туда же (нужен клик залогиненного пользователя по crafted-ссылке; SameSite=Lax частично мешает, но GET-навигация проходит) | `admin/server/Program.cs:101–126` |
| H2 | **`/internal/chat-triggers/*` и `/internal/chat-runs` — AllowAnonymous** и смонтированы вне auth-группы `/api/v1`: любой, кто дотягивается до Gateway, дёргает чат-запуски сценариев. В co-host-режиме это та же поверхность | `Gateway/Program.cs:723–774` |
| H3 | **Нет tenant/user-фильтрации чтений**: `/runs`, `/runs/{id}`, `/workflows`, `/projects`, `/sync/*` в keycloak-режиме отдают данные всех пользователей/тенантов любому аутентифицированному (`RunOptions.TenantId` есть, но на чтении не проверяется) | `Gateway/Program.cs:461–490` и др. |
| H4 | **`ValidateAudience = false` по умолчанию** (public-клиенты Keycloak): принимается токен, выпущенный любому клиенту realm — рекомендована явная audience-валидация (`flowforge-gateway`) или проверка `azp` | `Gateway/Program.cs:57–58` |

## Средние (логика/качество)

| # | Находка |
|---|---|
| M1 | Вебхук-запуск: `Task.Run(() => executor.ExecuteAsync(...))` без try/catch (UnobservedTaskException); остальные три сайта запуска catch имеют — несогласованно (`Program.cs:871`) |
| M2 | `lastNode`-режим вебхуков: busy-poll 100 мс × 300 итераций (до 30 с) с `store.GetAsync` в БД на каждой итерации; событийное завершение уже есть (`BroadcastingRunStore`) — использовать его |
| M3 | `/runs`: полная выборка в память (`store.ListAsync`), двойная энумерация (`Count()` + пагинация); фильтрация/пагинация должны уйти в SQL |
| M4 | `ListWebhookRoutesAsync` перечитывает все сценарии и узлы на каждый вебхук — нужен кеш с инвалидацией при сохранении |
| M5 | `RoleAccessStore`: кеш per-process — при нескольких репликах Gateway политика обновляется только на узле, обработавшем admin-запрос (RBAC расходится); нужна pub/sub-инвалидация или TTL |
| M6 | `InMemoryFormTicketStore`: секрет по умолчанию `flowforge-forms-dev` (в прод без конфига подписи подделываемы) + состояние in-memory (рестарт = потеря тикетов, нет шаринга) |
| M7 | `EnsureCreated()` без миграций и без ретрай-цикла — гонка холодного старта с PostgreSQL в compose |
| M8 | `POST /projects`, `/sync/export|import` — только blanket-авторизация, без per-capability гварда: любой аутентифицированный экспортирует все сценарии |
| M9 | Дефолты dev (CORS AllowAnyOrigin, auth none) без warning-лога в Production-окружении |

## Низкие (гигиена)

- ADR-0008 упоминается в 5+ файлах кода и тестах, но файла `docs/adr/ADR-0008-*.md` нет (в `docs/adr/` только 0001–0007) — нарушено жёсткое правило AGENTS.md «новое нетривиальное решение = новый ADR». Нет `docs/m7/` (отчёт этапа), `admin/README.md`, `deploy/keycloak` (на него ссылается `RbacAdminTests.cs:12`), сервиса Keycloak в `deploy/docker-compose.yml` — M7-режимы не воспроизводятся на dev-стенде.
- AGENTS.md устарел: «35 проектов в sln» (факт — 37), «12 тест-проектов» (факт — 13: M6/M7 добавили ClientCore.Tests); MAUI и AdminPanel — вне sln (собираются отдельными CI-шагами).
- `/templates` GET: цепочки null-forgiving `!` → NRE/500 на битом шаблоне.
- `/runs/{id}/resume`: бессмысленный `Task.Run` поверх уже асинхронного `ResumeAsync`.
- `ParseWorkflow` отдаёт наружу сырой `ex.Message` (утечка внутренних деталей).
- `RunRequestDto.UserId/TenantId` из body в none-режиме подделываемы (dev-допущение — задокументировать).
- README заявляет «472 теста» — удалённо не проверить; сверить в CI-логах.

## Что хорошо

- **RBAC-модель**: закрытый мир (неизвестная роль → всё запрещено), deny-приоритет, union политик ролей, кеш с инвалидацией на записи; блок-уровень (группы/блоки/deny) — модель целостная.
- **Тесты RBAC** (`RbacAdminTests.cs`, 7 фактов): регресс none-режима, гварды viewer/integrator/developer, admin CRUD end-to-end, невалидные политики — покрытие содержательное.
- **Keycloak JWT на Gateway**: OIDC discovery, `MapInboundClaims=false` + разворачивание `realm_access`/`resource_access`/`roles` в `ClaimTypes.Role`, политика `AdminOnly`, тест-режим изолирован и явно опционален («никогда в прод-конфиге»).
- Minimal API аккуратен: именованные контракты ошибок (`RBAC_*`), централизованный `RbacEditGuard`, userId из claims (не из body).
- CI: 5 джоб (валидация артефактов, promtool, клиент tsc/vitest/build/Playwright e2e, MAUI windows, dotnet+blame) — покрытие широкое.
- `client/dist` закоммичен и раздаётся Gateway'ем (ADR-0007 соблюдён).

## Статус пунктов плана 1–9

| Пункт | Статус |
|---|---|
| 1. Push в main | ✅ PR #48–#51 слиты |
| 3. Структура репо | ✅ 551 запись; sln 37 проектов; 13 сервисов; клиент DevExtreme + MAUI |
| 2. Ревью | ✅ этот отчёт |
| 4. Исправление ошибок | 🔄 данный PR: C1, H1, CI-сборка admin/server; остальное — follow-up |
| 5. DevExtreme-клиент | ✅ PR #48 (client/: SPA, i18n, undo, vitest + Playwright) |
| 6. MAUI-клиент | ✅ PR #49 (+ CI windows-джоба) |
| 8. CI | ✅ build.yml: 5 джоб (артефакты+schema, promtool, клиент tsc/vitest/build/e2e Playwright, MAUI windows, dotnet+blame), push+PR-триггеры; недавних запусков: 43, последние выводы: queued, success, success, success, success |
| 9. Админ-панель | ❌ незавершено: backend не компилировался (C1, чинится здесь), React-клиента нет (C2), docs/keycloak-провиженинг отсутствует |
| 7. Независимый аудит (RU) | 🚫 отложено |

## План исправлений (follow-up)

1. **PR fix/m7-adminpanel-critical (этот)**: C1 (KeycloakAdminClient + DI + CI-сборка admin/server), H1 (SSRF-гвард), отчёт ревью, счётчики AGENTS.md.
2. **Follow-up A (безопасность)**: H2 (секрет service-to-service на /internal), H3 (tenant/user-фильтрация чтений), H4 (audience), M8 (пер-capability гварды), M9 (prod-предупреждения).
3. **Follow-up B (производительность)**: M1–M5 (событийные вебхуки, SQL-пагинация, кеш маршрутов, распределённый RBAC-кеш).
4. **Follow-up C (M7-доставка)**: admin/client (React-панель), docker-compose Keycloak + realm-экспорт (роли 5 дефолтных), docs/m7 + ADR-0008, admin/README.md, M6 (формы в БД + fail-fast секрет).
