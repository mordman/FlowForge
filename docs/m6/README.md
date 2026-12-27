# M6 — Клиенты платформы

> **EN:** M6 delivers the platform clients: the DevExtreme web SPA (§6) and the
> .NET MAUI cross-platform client. M6.0 also closes client-facing API gaps
> (runs catalog, expression preview API, webhook URLs, promtool alerts).

## M6.0 — API-гэпы клиента (PR #46)

- `GET /api/v1/runs` — каталог запусков: фильтры `workflowId`/`status`, пагинация
  `page`/`pageSize` (≤200), сводки `RunSummary` (nodesTotal/Succeeded/Failed).
- `POST /api/v1/expressions/evaluate` — превью выражений редактора (§2):
  `={{ }}` / `{{ }}`, контекст `$json/$vars/$params`, секреты `[REDACTED]` (§7),
  ошибки `422 EXPR_ERROR`.
- Вебхуки (§18-27): `GET /api/v1/webhooks` + приёмники `/api/v1/webhooks/{route}`
  (prod) и `/api/v1/webhooks/test/{route}` (test) — раздельные URL;
  `responseMode onReceived` (202) / `lastNode` (синхронный ответ ≤30 c).
- `infra/observability/alerts.yml` — 7 alert-правил Prometheus (§11.6) +
  CI-джоба `promtool check rules` (§18-15).
- Тесты: `ClientApiTests` (5). Итог: **481/481** локально.

## M6.1 — DevExtreme SPA-клиент `client/` (PR #48)

**Стек:** Vite 8 + React 19 + TypeScript strict + DevExtreme 26.2 (React) —
[ADR-0007](../adr/ADR-0007-client-devextreme-canvas.md).

| Возможность (§6) | Реализация |
|---|---|
| Канвас | кастомный SVG (`src/canvas/Canvas.tsx`): drag, порты, data/control-рёбра с подписями, zoom/pan, миникарта, live-бейджи статусов (SignalR), счётчики портов |
| Toolbox | палитра `BlockPalette` — 20 групп каталога (202 блока), поиск, drag&drop на канвас |
| Панель параметров | `dxForm` автогенерация из JSON Schema блока (`dsl/schemaForm.ts`): строка/число/булево/список/JSON/дата/**выражение**/**селектор кредов** |
| Редактор выражений | живое превью через `POST /expressions/evaluate` (debounce 400 мс) — `ExpressionPreview` |
| VisualGroups (§6.1) | Ctrl+G — обёртка выбранных узлов в `layout.visualGroups[]` |
| Undo/Redo | `UndoStack` (снапшоты модели), Ctrl+Z/Y |
| Авто-layout | топологические волны (`dsl/model.ts autoLayout`) |
| Pin data (§6 Тест) | localStorage (изоляция по workflowId), только режим «Тест» — в прод-запуски не попадает |
| Режимы Тест/Прод | селектор в тулбаре; `environment=test` передаётся в POST /runs |
| Просмотр запуска | `RunPanel`: статусы узлов, ports, events-таймлайн, cancel/resume |
| История запусков | `GET /runs` + dxDataGrid, фильтры сценарий/статус, серверная пагинация |
| Креды (§7) | write-only: список метаданных + PUT upsert |
| Вебхуки (§18-27) | таблица маршрутов + копирование test/prod URL |
| RU/EN | словарь `i18n` + DevExtreme messages (868 ключей RU) |
| Горячие клавиши | Ctrl+S/Z/Y/G, Delete, Esc |

**Лицензия DevExtreme** («нет лицензии — добавлю позже»): без ключа всё
работает (trial-баннер); ключ вставляется БЕЗ правок кода —
`VITE_DEVEXTREME_LICENSE` (build) или Настройки → «Ключ DevExtreme» (runtime,
localStorage `ff:dx-license`) → `DevExpress.config({ license })`.

**Поставка:** `npm run build` → `client/dist` (коммитится), Gateway раздаёт
`/app` (PhysicalFileProvider). CI-джоба `client`: tsc/vitest(35)/vite build/
Playwright e2e(4, route-mock `/api/v1`).

**Проверено сквозно** (headless-браузер против реального Gateway):
каталог 202 блоков в 20 группах, открытие DSL в редактор, dxForm из JSON Schema,
превью выражения, тест-запуск со статусами узлов (Succeeded 2/2), история
запусков (GET /runs), RU-локализация виджетов.

## M6.2 — .NET MAUI-клиент (PR #49)

**Состав:**

- `src/clients/FlowForge.ClientCore` (net10.0) — переносимое ядро:
  REST-клиент `FlowForgeClient` (HttpClient, JSON), DTO M6.0+, DSL-модель
  (from/to DSL, VisualGroups, авто-раскладка, палитра цветов 20 групп),
  `UndoStack` (Try-семантика), `PinStore` (InMemory/File), SignalR
  `RunsHubClient` (**Microsoft.AspNetCore.SignalR.Client 10.0.16** — CVE-2026-70159 закрыт),
  локализация RU/EN. **29 xUnit-тестов** (ubuntu-CI, в основном sln).
- `src/clients/FlowForge.Maui` — C#-only MAUI-приложение (без XAML, без DevExpress —
  **лицензия не требуется**): TargetsFrameworks android/ios/maccatalyst/windows.
  Возможности: сценарии (список → редактор), канвас на GraphicsView
  (узлы/рёбра/группы, pan/pinch/tap-жесты, drag узлов, live-бейджи статусов запуска),
  палитра блоков каталога (202), инспектор (заголовок + JSON-конфиг + валидация),
  связи «источник ⇄ приёмник», VisualGroups, undo/redo, авто-раскладка,
  режим Тест/Прод, запуск + детали run (узлы/порты/события, cancel/resume,
  live: SignalR + поллинг), история запусков (фильтр статуса, пагинация),
  креды write-only (список + upsert), настройки (сервер/токен/язык RU-EN).
- CI: джоба `maui` (windows-latest): `dotnet workload install maui-windows` +
  сборка `-f net10.0-windows`.

**Верификация локально (Linux):** синтаксис всех 31 .cs — Roslyn-парсер (0 ошибок);
ClientCore — 29/29 тестов; основной sln — 505/505. MAUI-головы (windows/android)
собираются CI-джобой maui (Linux не умеет их целевые платформы — ограничение среды).
