# FlowForge Admin Panel (M7, ADR-0008)

Панель управления платформой: матрица «роль → доступы к блокам и операциям» (§13),
пользователи и роли Keycloak, обзор настроек. Состав:

```
admin/
├── server/   FlowForge.AdminPanel — ASP.NET Core: OIDC-вход, прокси на Gateway,
│              Keycloak Admin REST (сервисная учётка), раздача клиента
└── client/   React 19 + Vite + TS (dist коммитится — поставка «из коробки»);
               CI-джоба admin-client: typecheck + vitest + build
```

Gateway остаётся **единственным писателем** `role_access`: панель редактирует политики
через его API (`/api/v1/admin/roles`) — гварды применяются к реальному токену пользователя.

## Быстрый старт (dev, без Keycloak)

```bash
# 1. Gateway (режим none — панель открыта, dev-паритет M0–M6)
dotnet run --project src/services/FlowForge.Gateway        # http://localhost:5000

# 2. Панель
cd admin/client && npm ci && npm run build                  # dist/ — коммитится, но пересобери для верности
dotnet run --project admin/server                           # ASPNETCORE_URLS=http://localhost:5100
# → http://localhost:5100
```

Режим по умолчанию `AdminPanel:Mode=none`: аутентификации нет (как Gateway
`Authentication:Mode=none`). Прод-конфигурация — ниже.

## Быстрый старт (M7-стенд с Keycloak)

```bash
# 1. Инфраструктура + Keycloak (realm flowforge импортируется при первом старте)
docker compose -f deploy/docker-compose.yml --profile security up -d
#    Keycloak: http://localhost:8080 (admin/dev-only), realm flowforge

# 2. Gateway в keycloak-режиме (окружение Development — dev-стенд: FormsSecret/fail-fast не про прод)
Authentication__Mode=keycloak \
Authentication__Keycloak__Authority=http://localhost:8080/realms/flowforge \
Authentication__Keycloak__SpaClientId=flowforge-gateway \
Authentication__InternalSharedSecret=dev-internal-shared-secret \
dotnet run --project src/services/FlowForge.Gateway

# 3. Панель в keycloak-режиме
AdminPanel__Mode=keycloak \
AdminPanel__Keycloak__Authority=http://localhost:8080/realms/flowforge \
AdminPanel__Keycloak__ClientId=flowforge-admin \
AdminPanel__Keycloak__ClientSecret=dev-admin-secret \
AdminPanel__Keycloak__AdminClientId=flowforge-admin \
AdminPanel__Keycloak__AdminClientSecret=dev-admin-secret \
AdminPanel__Gateway=http://localhost:5000 \
ASPNETCORE_URLS=http://localhost:5100 \
dotnet run --project admin/server

# 4. Вход: admin / dev-only (роль admin) → http://localhost:5100
```

Realm-экспорт `deploy/keycloak/flowforge-realm.json`: роли §13 (admin, developer,
integrator, analyst, viewer), public-клиент `flowforge-gateway`, confidential-клиент
`flowforge-admin` + сервисная учётка с правом `manage-users`, dev-пользователи
admin/developer/viewer (пароль `dev-only`).

## Конфигурация

### admin/server (панель)

| Ключ | Назначение | По умолчанию |
|---|---|---|
| `AdminPanel:Mode` | `none` (dev без аутентификации) \| `keycloak` (OIDC) | `none` |
| `AdminPanel:Gateway` | базовый URL Gateway | `http://localhost:5000` |
| `AdminPanel:Keycloak:Authority` | realm Keycloak (`…/realms/flowforge`) | — |
| `AdminPanel:Keycloak:ClientId/ClientSecret` | OIDC-клиент панели (`flowforge-admin`; public — секрет пуст) | `flowforge-admin` / — |
| `AdminPanel:Keycloak:AdminClientId/AdminClientSecret` | сервисная учётка Keycloak Admin REST (право `manage-users`); без — `501 KEYCLOAK_NOT_CONFIGURED` | — |

### Gateway (внешняя сторона — см. `src/services/FlowForge.Gateway/Program.cs`)

| Ключ | Назначение |
|---|---|
| `Authentication:Mode` | `none` \| `keycloak` \| `test` (CI, X-Test-*) |
| `Authentication:Keycloak:Authority` | тот же realm, что у панели |
| `Authentication:Keycloak:SpaClientId` | клиент SPA для azp-allowlist (H4) |
| `Authentication:Keycloak:AllowedClients` | явный CSV-allowlist клиентов (`azp`) |
| `Authentication:InternalSharedSecret` | сервисный токен ChatGateway→Gateway (`/internal/*`); **обязателен** в keycloak-режиме (иначе 503) |
| `FlowForge:FormsSecret` | подпись форм/согласований; в **Production отсутствие = отказ запуска** (fail-fast, follow-up C) |

## API панели (для client/)

| Эндпоинт | Назначение |
|---|---|
| `GET /admin/api/whoami` | текущий пользователь панели + режим |
| `GET /admin/login` · `GET /admin/logout` | OIDC-вход (challenge) / выход |
| `ANY /admin/api/gateway/{path}` | прокси на Gateway `/api/v1/{path}` (перенос access-токена; path только относительный — SSRF-гвард) |
| `GET /admin/api/keycloak/users` | пользователи realm с realm-ролями (501 без сервисной учётки) |
| `POST/DELETE /admin/api/keycloak/users/{id}/roles/{role}` | назначить/снять realm-роль |
| `GET /healthz` | health-check панели |

Матрица ролей через прокси: `GET/PUT/DELETE /admin/api/gateway/admin/roles…`,
`GET /admin/api/gateway/admin/block-groups`, `GET /admin/api/gateway/admin/settings` —
см. `RbacAdmin.cs` (Gateway).

## CI

- `admin/server` — шаг в джобе `dotnet` (вне sln, AGENTS.md);
- `admin/client` — джоба `admin-client`: `npm ci` → `tsc --noEmit` → `vitest run` → `vite build`
  (dist коммитится; джоба ловит дрейф исходников относительно поставки).

## Диагностика

| Симптом | Причина / действие |
|---|---|
| `501 KEYCLOAK_NOT_CONFIGURED` на вкладке «Пользователи» | не заданы `AdminPanel:Keycloak:AdminClientId/Secret` (клиент с `manage-users`; на M7-стенде — `flowforge-admin`/`dev-admin-secret`) |
| Панель не видит права Gateway (`Обзор` — «сессия не аутентифицирована») | прокси не перенёс токен: панель должна быть в `keycloak`-режиме и пользователь — через OIDC (не аноним) |
| `503 INTERNAL_SECRET_REQUIRED` в Gateway | keycloak-режим без `Authentication:InternalSharedSecret` (ChatGateway↔Gateway) |
| Вход сбрасывает на `/` без сессии | redirect_uri не клиента: проверь `AdminPanel:Keycloak:ClientId` и порты (5100) в redirectUris realm |
| Gateway не стартует в Production: «FormsSecret…» | fail-fast follow-up C: задай `FlowForge:FormsSecret` |

Ограничения панели (задокументировано в ADR-0008): формы/согласования — in-memory (persist
в БД — follow-up M6); кеш политик Gateway — TTL 30 c (расхождение реплик ≤30 с);
realm-экспорт — dev-стенд, прод-конфиг Keycloak — вне репозитория.
