# Follow-up A (безопасность) — реализация — 2026-12-28

PR закрывает блок A плана исправлений из `docs/m7/code-review-2026-12-28.md` (ревью M7, пункт 2):
**H2, H3, H4, M8, M9**. Критические C1/C2 и H1 закрыты в `fix/m7-adminpanel-critical` (PR #52).

## Что изменилось

| # | Находка | Исправление |
|---|---|---|
| H2 | `/internal/chat-triggers/*`, `/internal/chat-runs` — AllowAnonymous: кто угодно дёргает чат-запуски сценариев | Сервисный секрет `Authentication:InternalSharedSecret`: задан → обязателен заголовок `X-Internal-Token` (401 при отсутствии/неверном, сравнение constant-time по SHA-256); keycloak-режим без секрета → **503 `INTERNAL_SECRET_REQUIRED`** (fail closed); none/test без секрета — открыто (dev-паритет M0–M6). `ChatGateway/GatewayForwarder` шлёт заголовок симметрично |
| H3 | чтения без tenant/user-фильтрации: `/runs`, `/runs/{id}` и др. отдают данные всех пользователей любому аутентифицированному | `/runs`, `/runs/{id}`, `/runs/{id}/cancel|resume|events`: в аутентифицированном режиме видны запуски **своего тенанта и свои UserId** (роль admin — весь тенант); чужие → 404 (существование не раскрываем) |
| H4 | `ValidateAudience=false` по умолчанию — принимается токен, выпущенный любому клиенту realm | **azp-allowlist**: у public-клиентов Keycloak `aud` неинформативен («account»), поэтому валидируется `azp` (клиент, получивший токен). Дефолт: `flowforge-gateway`, `flowforge-admin`, + `SpaClientId` (если задан); явный список — `Authentication:Keycloak:AllowedClients` (CSV); opt-out — `DisableClientValidation=true` |
| M8 | `POST /projects`, `POST /sync/export`, `GET /workflows/{id}(/export)` — blanket-авторизация: любой аутентифицированный экспортирует все определения сценариев | Гварды `canEditWorkflows`: `RBAC_EDIT_DENIED` (проекты, полный DSL `GET /workflows/{id}`) / `RBAC_EXPORT_DENIED` (экспорт DSL, `POST /sync/export`). Списки имён (`GET /workflows`, `GET /projects`) остаются аутентифицированным: модель не хранит владельца сценария — тенант-шеринг задокументирован здесь |
| M9 | dev-дефолты (CORS AllowAnyOrigin, auth none) молчат в прод | Warning-лог в Production при: auth none; CORS без ограничений; FormsSecret по умолчанию; InternalSharedSecret не задан в keycloak-режиме; отключённой azp-проверке |

## Новый конфиг

| Ключ | Назначение |
|---|---|
| `Authentication:InternalSharedSecret` | общий секрет ChatGateway ↔ Gateway для `/internal/*` (обязателен в keycloak-режиме) |
| `Authentication:Keycloak:AllowedClients` | CSV-allowlist клиентов Keycloak для azp-проверки |
| `Authentication:Keycloak:DisableClientValidation` | `true` — отключить azp-проверку (debug; предупреждение в прод-логе) |

## Тесты (`RbacAdminTests`, +4 факта)

- сервисный секрет `/internal`: 401 без токена и с неверным, 404 (гвард пройден) с верным;
- keycloak без секрета — 503 `INTERNAL_SECRET_REQUIRED`;
- видимость запусков: владелец видит, чужой — 404 и пусто в списке, админ — весь тенант;
- viewer: отказы `RBAC_EDIT_DENIED`/`RBAC_EXPORT_DENIED` на DSL/экспорт/проекты; админ — успехи.

## Осталось в плане (Follow-up B/C)

B: M1–M5 (производительность). C: admin/client (React), Keycloak в compose + realm-экспорт, ADR-0008, admin/README.md, формы в БД (M6).
