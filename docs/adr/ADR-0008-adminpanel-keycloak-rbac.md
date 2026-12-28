# ADR-0008: Панель управления, Keycloak и блочный RBAC (M7, §13)

- Статус: принято (M7, follow-up C)
- Контекст: ТЗ §13 «настройка доступов к блокам», §8 (границы сервисов), ревью M7 `docs/m7/code-review-2026-12-28.md`
- Дата: 2026-12-28

## Контекст

M7 закрывает §13: аутентификация (Keycloak), роли платформы и **блочный RBAC** — доступ
ролей к группам/блокам каталога (202 блока / 20 групп, §5) и к операциям платформы
(редактирование/запуск/креды/управление ролями). Модель исполнения реализована в Gateway
(`RbacAdmin.cs`: `RoleAccessPolicy` на роль в таблице `role_access`, гварды на
сохранение/импорт/запуск, фильтр палитры `GET /blocks`), но для эксплуатации не хватает
двух вещей:

1. **Инструмента администратора** — экранов матрицы «роль → группы/блоки/capabilities»,
   пользователей и их ролей (§13 «настройка доступов» руками, а не SQL по `role_access`).
2. **Воспроизводимого стенда** — Keycloak с realm `flowforge` (5 дефолтных ролей, клиенты
   платформы) на dev-стенде: без него M7-режимы не воспроизводятся и панель нельзя
   проверить end-to-end.

Ревью M7 (код-ревью 2026-12-28, находки C1/C2, H1–H4, M1–M9) зафиксировало: AdminPanel
не компилировался и не собирался в CI (C1), UI панели отсутствовал (C2) — `\admin\` не
содержал клиента; Keycloak не было в `deploy/docker-compose.yml`; ссылки на «ADR-0008»
в коде/тестах не вели на существующий файл.

## Решение

### 1. Архитектура панели: отдельный фронт-проект с прокси, Gateway — единственный писатель

Панель — **отдельный процесс** `admin/server` (ASP.NET Core, вне `src/FlowForge.sln`,
собирается отдельным CI-шагом; санити-правило AGENTS.md) + React-клиент `admin/client`.
Панель **не пишет в `role_access` напрямую**: PUT/DELETE политик идут через прокси
`/admin/api/gateway/{path}` → Gateway `/api/v1/admin/*` — ролевые гварды Gateway
(`AdminOnly`, capability-гварды follow-up A) применяются к реальному токену пользователя.
Единый писатель `role_access` = Gateway; инвариант прод-конфигурации: изменять политики
можно только через защищённую поверхность Gateway (и прямой SQL миграций, при необходимости).

Прокси переносит `access_token` пользователя (SaveTokens OIDC-сессии). Защита от SSRF
(follow-up, ревью H1): `path` обязан быть относительным — абсолютный URI отвергается
`400 PATH_MUST_BE_RELATIVE`, `HttpClient.BaseAddress` нельзя обойти с токеном.

### 2. Аутентификация: OIDC Authorization Code + PKCE; режимы none | keycloak

`AdminPanel:Mode`:

- `none` — dev-режим без Keycloak: панель открыта (dev-паритет `Authentication:Mode=none`
  Gateway, M0–M6); в CI — только test-режимы Gateway, панель не деплоится.
- `keycloak` — OIDC против realm `flowforge`: confidential-клиент `flowforge-admin`
  (Authorization Code + PKCE, cookie `flowforge-admin` HttpOnly SameSite=Lax, 8 ч),
  `preferred_username` + realm-роли в claims.

Пользователи/роли через **Keycloak Admin REST сервисной учёткой** (client_credentials,
кеш токена): `AdminPanel:Keycloak:AdminClientId/AdminClientSecret` — клиент с правом
`manage-users` realm-management. Без конфига эндпоинты отвечают `501 KEYCLOAK_NOT_CONFIGURED`
(fail-safe, не fail-open — как `Authentication:InternalSharedSecret` для `/internal/*`).

### 3. Модель RBAC — уже в Gateway (§13), панель только редактор

Модель (без изменений, `RbacAdmin.cs`): политика на роль —
`allowAllBlocks` ∪ `allowedGroups` ∪ `allowedBlocks` − `deniedBlocks`, 4 capability-флага;
эффективные права пользователя — **union политик его ролей**; **deny-приоритет**;
**закрытый мир** (роль без политики → всё запрещено, включая неизвестные роли).
Имя роли совпадает с realm-ролью Keycloak (regex `^[a-z0-9][a-z0-9-]{1,31}$`), а дедуп/валидация
групп — на сервере (панель лишь зеркалит правила в клиентской валидации UX).

### 4. UI: React без DevExtreme — компактный внутренний инструмент

`admin/client` — React 19 + Vite + TypeScript strict (как `client/` ADR-0007), но **без
DevExtreme**: панель — внутренний инструмент (3 экрана: обзор/роли/пользователи),
не продуктовый редактор; минимум зависимостей = меньше поверхности обновлений/лицензий
(§15). Сборка `admin/client/dist` **коммитится** (поставка «из коробки», как `client/dist`
в ADR-0007); CI-джоба `admin-client` (typecheck + vitest + vite build) защищает от дрейфа
исходников относительно поставки. Экраны:

- **Обзор** — настройки платформы (GET `admin/settings`, без секретов), группы каталога со
  счётчиками, состояние хранилища политик (`db|seed|fallback`), эффективные права текущего
  пользователя (GET `auth/whoami`);
- **Роли и доступы §13** — список политик, редактор (группы-чекбоксы, CSV-блоки,
  deny-список, capabilities, AllowAllBlocks), создание/удаление политик (PUT/DELETE через прокси);
- **Пользователи Keycloak** — realm-пользователи с ролями (`users?max=100` +
  `role-mappings` на пользователя), назначение/снятие ролей (POST/DELETE role-mappings).

### 5. Dev-стенд: Keycloak в compose по профилю `security` + realm-экспорт

`deploy/keycloak/flowforge-realm.json` — воспроизводимый realm: 5 дефолтных ролей §13
(admin/developer/integrator/analyst/viewer), public-клиент `flowforge-gateway` (SPA +
dev-токены), confidential-клиент `flowforge-admin` (PKCE) **с сервисной учёткой
`manage-users`** (service-account в import), dev-пользователи admin/developer/viewer
(пароли `dev-only`). Compose-сервис `keycloak` (quay.io/keycloak:26.2, `start-dev
--import-realm`) включается `docker compose --profile security up -d` — базовый dev-стенд
не тяжелеет. Экспорт realm — код/JSON в репо (правило AGENTS.md: конфигурация as code).

Пароли/секрета dev-учёток — `dev-only`/`dev-admin-secret`: только dev-стенд; прод-конфиг
Keycloak — вне репо (секреты в конфиге поставки, не в DSL/логах, §13).

### 6. Секреты/жёсткие отказы (следствия follow-up A/C)

- `Authentication:InternalSharedSecret` — сервисный токен ChatGateway→Gateway (`/internal/*`,
  fail closed 503 в keycloak-режиме без секрета);
- azp-allowlist H4 (public-клиенты: `aud`=«account» неинформативен → валидируем `azp`);
- **FormsSecret fail-fast** (follow-up C, M6): `FlowForge:FormsSecret` не задан/равен
  dev-ключу в Production → Gateway **не стартует** (подпись форм/согласований §4.16
  известным ключом = подделываемые тикеты; замена громкого предупреждения M9).

## Следствия

- `docs/m7/README.md` — отчёт этапа; `admin/README.md` — запуск/конфигурация панели и стенда.
- Формы/согласования остаются **in-memory** (`InMemoryFormTicketStore`): рестарт = потеря
  открытых тикетов, нет шаринга между репликами — задокументированное ограничение,
  persist в БД — отдельный follow-up M6 (не блокер: тикеты single-use, TTL 24 ч).
- `RoleAccessStore` — TTL-кеш 30 c (follow-up B/M5): расхождение реплик Gateway ≤30 с;
  pub/sub-инвалидация — M7+.
- Панель показывает policies «как есть»; живые effective-права пользователя — через
  `auth/whoami` (union, deny-приоритет) — не дублируется в клиенте.
- Развитие: аудит-лог изменений политик (кто изменил `role_access` — `updatedBy` уже
  пишется), SSO для `client/` SPA (SpaClientId из Gateway-конфига) — вне M7.
