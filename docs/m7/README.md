# M7 — Аутентификация, RBAC §13 и панель управления (отчёт этапа)

> Отчёт этапа M7 и плана исправлений по его итогам. История поставки — PR #48–#59.
> Ревью-документы этапа: `code-review-2026-12-28.md`, `security-fixes-2026-12-28.md`,
> `perf-fixes-2026-12-28.md`, `followups-2026-12-28.md`, `db15-migrations-2026-12-29.md` —
> этот README связывает их в целое. После этапа: `audit-independent-2026-12-29.md`
> (независимый аудит) → `fixes-2026-12-29.md` (исправления) → `recheck-2026-12-29.md`
> (повторная проверка) — все в `main` с PR #61–#62 и далее.

## Состав этапа (§13 ТЗ + delivery M6.2/M7)

| Блок | Содержание | Поставка |
|---|---|---|
| Аутентификация Gateway | Keycloak JWT Bearer (OIDC discovery, `MapInboundClaims=false`, роли из `realm_access`/`resource_access`/`roles`), режимы `none`/`keycloak`/`test` | PR #51 |
| Блочный RBAC §13 | `RoleAccessPolicy` на роль (таблица `role_access`), union политик ролей, deny-приоритет, закрытый мир; гварды сохранения/импорта/запуска; фильтр палитры `GET /blocks`; сид 5 дефолтных ролей | PR #51 |
| Клиенты | DevExtreme SPA (`client/`, §6) и MAUI (`src/clients/`) | PR #48, #49 |
| Панель управления | `admin/server` (OIDC + прокси + Keycloak Admin REST) + `admin/client` (React: обзор, матрица ролей, пользователи) | PR #51, #55 |
| Keycloak-стенд | compose-профиль `security` + realm-экспорт (5 ролей, клиенты, сервисная учётка) | PR #55 |
| Тикеты форм/согласований | persist в `form_tickets` (DbFormTicketStore, ADR-0009): рестарт Gateway не теряет открытые карточки | PR #56 |
| Инвалидация RBAC-кеша | «pub/sub» через БД-эпоху MAX(UpdatedAt) + опрос 5 c (ADR-0009): сходимость реплик ≤5 c | PR #56 |
| Миграции прод-БД (DB-15 §4.14) | `Migrations/002_m7_rbac_forms_pg.sql` — идемпотентный DDL `role_access` + `form_tickets` для существующих PG-БД (созданных до M7 / до follow-up D) | PR #57 |

## План исправлений по ревью — статус

Ревью `code-review-2026-12-28.md`: 2 критические, 4 высокие, 9 средних находок.

| Блок | Находки | PR | Статус |
|---|---|---|---|
| Критические | C1 AdminPanel не компилируется, CI не собирает admin/server; H1 SSRF-прокси | #52 | ✅ в main |
| Follow-up A (безопасность) | H2 секрет `/internal`, H3 тенант/видимость запусков, H4 azp-allowlist, M8 capability-гварды, M9 прод-предупреждения | #53 | ✅ в main |
| Follow-up B (производительность) | M1 try/catch вебхуков, M2 событийное ожидание (RunCompletionWaiter), M3 SQL-пагинация `/runs`, M4 кеш маршрутов, M5 TTL RBAC-кеша | #54 | ✅ в main |
| Follow-up C (доставка панели + стенд) | C2 React-клиент панели; Keycloak в compose + realm-экспорт; ADR-0008; admin/README.md; отчёт этапа; CI admin/client; FormsSecret fail-fast; realm-роли пользователей в KeycloakAdminClient | #55 | ✅ в main |
| **Follow-up D (очередь «Осталось»)** | формы в БД (form_tickets, M6); pub/sub-инвалидация кеша политик через БД-эпоху (M7+) | **#56** | ✅ |
| DB-15 (§4.14) | миграционные SQL-скрипты для существующих прод-БД (EnsureCreated новых таблиц не добавляет) | **#57** | ✅ |
| Дрейф client/dist (PR #56) | закоммиченный бандл не содержал signalr.ts — поставка пересобрана | **#59** | ✅ |
| Осталось (вне M7) | независимый аудит (пункт 7 плана — отложен) | — | 📋 follow-up |

## Follow-up D — что в PR #56 (ADR-0009)

1. **`form_tickets` + `DbFormTicketStore`** (M6, §4.16): 20-я таблица схемы (Token PK,
   workflow/run/node/eventKey, FieldsJson/OptionsJson/DecisionsJson, quorum, Used,
   ExpiresAt+индекс); single-use consume и quorum-накопление атомарны per-процесс;
   зачистка истёкших — при выдаче; подпись не хранится — пересчитывается из
   `FlowForge:FormsSecret` при чтении; легаси-БД без таблицы — in-memory
   (StorageMode=fallback, виден в `/admin/settings` → `formsStorage`).
2. **Pub/sub-инвалидация кеша политик** (M7+, §13): эпоха политик = MAX(UpdatedAt) по
   role_access тенанта; `RoleAccessCacheInvalidator` (BackgroundService) опрашивает эпоху
   (`Rbac:PolicyCachePollSeconds`, дефолт 5 c, 0 — выкл); сходимость реплик ≤5 c
   (было ≤30 c по TTL); TTL 30 c остаётся страховкой. Эндпоинт `POST /approvals/{token}`
   перечитывает тикет после голосования (DB-сторы возвращают снимки — иначе кворум
   считался бы по устаревшему снимку).
3. Отчёт follow-up — `followups-2026-12-28.md`; индекс ADR дополнен (ADR-0008 был пропущен
   в индексе — добавлен вместе с ADR-0009).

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

## DB-15 — что в PR #57

1. **`Migrations/002_m7_rbac_forms_pg.sql`** — идемпотентный инкремент для существующих
   прод-БД PostgreSQL: `role_access` (M7 §13) + `form_tickets` (M6 §4.16, ADR-0009) +
   индексы `IX_form_tickets_*`, каждый DDL под `IF NOT EXISTS`; тела таблиц байт-в-байт из
   артефакта `001_initial_pg.sql`. `EnsureCreated` полную схему создаёт только в пустой БД —
   легаси-БД до M7/до follow-up D оставались в fallback-режимах (storage/formsStorage).
2. **`Migrations/README.md`** — применение (psql / блок `DB.DbMigration`: scriptsFolder,
   dryRun, журнал `schema_migrations`), проверка после (storage=db, formsStorage=db),
   рестарт Gateway, конвенция следующих миграций (001 перегенерация + 00N-инкремент +
   обновление тестов дрифт-гварда).
3. **Тесты** (`MigrationTests.cs`): дрифт-гвард 002 против артефакта 001 + семантика
   восстановления db-режима на легаси-схеме. Отчёт — `db15-migrations-2026-12-29.md`.

## Чек-лист приёмки (§18 применительно к M7)

- [x] Роли §13 определены и сидируются: admin/developer/integrator/analyst/viewer (`role_access`, `RoleAccessStore.SeedDefaults`)
- [x] Гварды RBAC применяются на: сохранение/импорт/активацию сценариев, запуск, экспорт DSL, проекты, креды, каталог (`GET /blocks` фильтр) — регрессионные тесты `RbacAdminTests`
- [x] Панель: вход OIDC, матрица ролей редактируется и сохраняется через Gateway-API, пользователи Keycloak управляются ролями (проверяется на M7-стенде: `docker compose --profile security up`, admin/dev-only)
- [x] Keycloak-стенд воспроизводим из репо (realm-экспорт, compose-профиль `security`)
- [x] ADR-0008 написан и соответствует коду; admin/README.md — запуск и конфигурация
- [x] Сборка admin/server (dotnet) и admin/client (typecheck+тесты+сборка) верифицированы **локально** (PR #58/#59): Actions на репо не выполняются (check-runs пусты у всех PR #48–#59) — полный прогон «как-CI»: dotnet 525/525, артефакты/promtool/tsc/vitest/vite — зелёные (MAUI — windows-only, Playwright e2e — вне песочницы)
- [x] FormsSecret: Production без секрета не стартует (fail-fast), dev-стенд без изменений
- [x] Формы/согласования persist в БД: form_tickets + DbFormTicketStore (PR #56, ADR-0009) — рестарт Gateway не теряет открытые карточки; легаси-БД — in-memory fallback
- [x] Pub/sub-инвалидация кеша политик между репликами: БД-эпоха MAX(UpdatedAt) + опрос 5 c (PR #56, ADR-0009); TTL 30 c — страховка
- [x] Миграции для существующих прод-БД (DB-15 §4.14): `002_m7_rbac_forms_pg.sql` — идемпотентный DDL `role_access`/`form_tickets`, тела дрифт-гвардятся тестом; применение — psql или блок `DB.DbMigration`, конвенция — `Migrations/README.md` (PR #57)

## Допущения и ограничения (зафиксированы)

- **Realm-экспорт — dev-стенд**: секреты `dev-only`/`dev-admin-secret` не для прода;
  прод-конфиг Keycloak — в конфигурации поставки, вне репо (§13: секреты не в DSL/логах).
- **Кеш политик**: pub/sub-инвалидация через БД-эпоху (follow-up D, ADR-0009: опрос 5 c,
  дефолт) — сходимость реплик ≤5 c; TTL 30 c (follow-up B/M5) остаётся страховкой.
  Полноценный брокер (LISTEN/NOTIFY, Redis) — альтернативы в ADR-0009.
- **Тикеты форм** — persist в form_tickets (follow-up D, ADR-0009): рестарт Gateway
  сохраняет открытые карточки; тикеты single-use с TTL 24 ч; подпись пересчитывается
  из секрета при чтении; легаси-БД без таблицы — StorageMode=fallback (in-memory).
- **`/runs` и чтения** — свой тенант + свои запуски (админ — весь тенант), «владельца»
  у сценария в модели нет — тенант-шеринг задокументирован в security-fixes (PR #53).
- **Панель не пишет `role_access` напрямую** — только через Gateway (ADR-0008, инвариант).
- **Actions на репо не выполняются**: check-runs пусты у всех PR #48–#59 — код верифицируется локальными прогонами, эквивалентными джобам build.yml (PR #58: dotnet build/test 525/525 + admin/server; PR #59: клиентские tsc/vitest/vite + дрейф dist; промтол и валидатор артефактов — зелёные). MAUI (net10.0-windows) не воспроизводим на Linux; Playwright e2e — требует браузер+стенд.
- **Миграционные SQL-скрипты для существующих прод-БД** (EnsureCreated новых таблиц не
  добавляет) — поставлены (DB-15, §4.14): `Migrations/002_m7_rbac_forms_pg.sql` —
  идемпотентный DDL role_access/form_tickets; применение и конвенция —
  `Migrations/README.md` (PR #57, отчёт db15-migrations-2026-12-29.md).
