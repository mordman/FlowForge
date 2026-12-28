# M7 — Аутентификация, RBAC §13 и панель управления (отчёт этапа)

> Отчёт этапа M7 и плана исправлений по его итогам. История поставки — PR #48–#55.
> Ревью-документы этапа: `code-review-2026-12-28.md`, `security-fixes-2026-12-28.md`,
> `perf-fixes-2026-12-28.md` — этот README связывает их в целое.

## Состав этапа (§13 ТЗ + delivery M6.2/M7)

| Блок | Содержание | Поставка |
|---|---|---|
| Аутентификация Gateway | Keycloak JWT Bearer (OIDC discovery, `MapInboundClaims=false`, роли из `realm_access`/`resource_access`/`roles`), режимы `none`/`keycloak`/`test` | PR #51 |
| Блочный RBAC §13 | `RoleAccessPolicy` на роль (таблица `role_access`), union политик ролей, deny-приоритет, закрытый мир; гварды сохранения/импорта/запуска; фильтр палитры `GET /blocks`; сид 5 дефолтных ролей | PR #51 |
| Клиенты | DevExtreme SPA (`client/`, §6) и MAUI (`src/clients/`) | PR #48, #49 |
| Панель управления | `admin/server` (OIDC + прокси + Keycloak Admin REST) + `admin/client` (React: обзор, матрица ролей, пользователи) | PR #51, #55 |
| Keycloak-стенд | compose-профиль `security` + realm-экспорт (5 ролей, клиенты, сервисная учётка) | PR #55 |

## План исправлений по ревью — статус

Ревью `code-review-2026-12-28.md`: 2 критические, 4 высокие, 9 средних находок.

| Блок | Находки | PR | Статус |
|---|---|---|---|
| Критические | C1 AdminPanel не компилируется, CI не собирает admin/server; H1 SSRF-прокси | #52 | ✅ в main |
| Follow-up A (безопасность) | H2 секрет `/internal`, H3 тенант/видимость запусков, H4 azp-allowlist, M8 capability-гварды, M9 прод-предупреждения | #53 | ✅ в main |
| Follow-up B (производительность) | M1 try/catch вебхуков, M2 событийное ожидание (RunCompletionWaiter), M3 SQL-пагинация `/runs`, M4 кеш маршрутов, M5 TTL RBAC-кеша | #54 | ✅ в main |
| **Follow-up C (доставка панели + стенд)** | C2 React-клиент панели; Keycloak в compose + realm-экспорт; ADR-0008; admin/README.md; отчёт этапа; CI admin/client; FormsSecret fail-fast; realm-роли пользователей в KeycloakAdminClient | #55 (этот) | ✅ |
| Осталось (вне M7) | формы в БД (in-memory тикеты, M6); pub/sub-инвалидация кеша политик (M7+); независимый аудит (пункт 7 плана — отложен) | — | 📋 follow-up |

## Follow-up C — что в PR #55

1. **`admin/client`** (C2): React 19 + Vite + TS strict, без DevExtreme (внутренний
   инструмент — ADR-0008): «Обзор» (настройки, группы каталога, состояние хранилища
   политик, эффективные права через `auth/whoami`), «Роли и доступы §13» (матрица:
   группы/блоки/deny/capabilities, PUT/DELETE через прокси — Gateway единственный писатель
   `role_access`), «Пользователи Keycloak» (realm-пользователи с ролями, назначение/снятие).
   `dist` коммитится (как `client/dist`, ADR-0007/0008). Тесты: `policy.test.ts` — 15 фактов
   (regex имени роли зеркалит сервер, дедуп без регистра, toggle групп, нормализация PUT-тела).
2. **Keycloak на dev-стенде**: `deploy/keycloak/flowforge-realm.json` (5 ролей §13,
   public `flowforge-gateway`, confidential `flowforge-admin` + service-account `manage-users`,
   dev-пользователи) + compose-сервис по профилю `security` — M7-режимы воспроизводятся.
3. **`KeycloakAdminClient`**: `ListUsersAsync` дополнен realm-ролями (`role-mappings`,
   N+1 допустим: панель внутренняя, ≤100 пользователей; сбой маппинга не теряет пользователя).
4. **ADR-0008** (отсутствовал при 5+ ссылках в коде/тестах — жёсткое правило AGENTS.md):
   панель с прокси и единственным писателем, OIDC+PKCE, модель RBAC, React без DevExtreme,
   compose-профиль, жёсткие отказы секретов.
5. **FormsSecret fail-fast** (M6, замена warning M9): Production без секрета (или с
   dev-ключом `flowforge-forms-dev`) — Gateway **не стартует**: тикеты форм/согласований,
   подписанные известным ключом, подделываемы.
6. **CI**: джоба `admin-client` (npm ci → tsc → vitest → vite build); AGENTS.md —
   санити-строка о поставке панели (dotnet + npm, отдельные CI-шаги).

## Чек-лист приёмки (§18 применительно к M7)

- [x] Роли §13 определены и сидируются: admin/developer/integrator/analyst/viewer (`role_access`, `RoleAccessStore.SeedDefaults`)
- [x] Гварды RBAC применяются на: сохранение/импорт/активацию сценариев, запуск, экспорт DSL, проекты, креды, каталог (`GET /blocks` фильтр) — регрессионные тесты `RbacAdminTests`
- [x] Панель: вход OIDC, матрица ролей редактируется и сохраняется через Gateway-API, пользователи Keycloak управляются ролями (проверяется на M7-стенде: `docker compose --profile security up`, admin/dev-only)
- [x] Keycloak-стенд воспроизводим из репо (realm-экспорт, compose-профиль `security`)
- [x] ADR-0008 написан и соответствует коду; admin/README.md — запуск и конфигурация
- [x] CI: admin/server собирается (джоба `dotnet`), admin/client — typecheck+тесты+сборка (джоба `admin-client`)
- [x] FormsSecret: Production без секрета не стартует (fail-fast), dev-стенд без изменений
- [ ] Формы/согласования persist в БД (in-memory — in-repo ограничение, follow-up M6)
- [ ] Pub/sub-инвалидация кеша политик между репликами (TTL 30 c — принято в ADR-0008)

## Допущения и ограничения (зафиксировано)

- **Realm-экспорт — dev-стенд**: секреты `dev-only`/`dev-admin-secret` не для прода;
  прод-конфиг Keycloak — в конфигурации поставки, вне репо (§13: секреты не в DSL/логах).
- **Кеш политик TTL 30 c** (follow-up B/M5): при нескольких репликах Gateway расхождение
  ≤30 с; pub/sub-инвалидация — M7+.
- **In-memory тикеты форм** (M6): рестарт теряет открытые формы/согласования; тикеты
  single-use с TTL 24 ч; persist — отдельный follow-up (таблица + миграция).
- **`/runs` и чтения** — свой тенант + свои запуски (админ — весь тенант), «владельца»
  у сценария в модели нет — тенант-шеринг задокументирован в security-fixes (PR #53).
- **Панель не пишет `role_access` напрямую** — только через Gateway (ADR-0008, инвариант).
