# ADR-0007: Клиент M6 — DevExtreme SPA с кастомным канвасом (license-ready)

- Статус: принято (M6.1)
- Контекст: ТЗ §6 «Визуальный редактор (DevExpress/DevExtreme)» + §15 (лицензии)
- Дата: 2026-12-27

## Контекст и решение

Требование §6 — канвас на **dxDiagram** с кастомными фигурами, при этом явно
предусмотрен **критерий замены**: «если dxDiagram не поддерживает кастомные
фигуры, редактирование, live-бейджи или 500 узлов при 60 fps — кастомный canvas
поверх DevExtreme-обвязки с обоснованием в ADR».

Ограничения, зафиксированные при проектировании M6.1:

1. **Live-бейджи статусов узлов** (queued/running/success/failed/skipped) в
   ходе запуска + счётчики портов (§6 «Просмотр запуска») — динамическое
   пере-стилизация фигур dxDiagram на лету не покрывается декларативной
   моделью привязки dxDiagram (customShapes статичны на время жизни виджета).
2. **VisualGroup как контейнер канваса** с нормализованной геометрией
   (сворачивание/разворот с восстановлением layout, §6.1) — контейнерная
   модель dxDiagram не сохраняет свободные координаты детей в DSL `layout.visualGroups[]`.
3. **Порты-коннекторы и рёбра §1.1** (data/control, условие onSuccess/onFailure/…,
   подпись на ребре) — в связке с pin-инспектором (§6) и выражениями-превью.
4. **500 узлов при 60 fps** — SVG-канвас с виртуализацией по viewport
   (виртуализация — план оптимизации; MVP-цель — 500 узлов в DOM, см. тесты).

**Решение**: кастомный SVG-канвас (`client/src/canvas/Canvas.tsx`) поверх
DevExtreme-обвязки — ровно по предусмотренному ТЗ пути замены. DevExtreme
используется для: оболочки (List/Toolbar), палитры (TreeView/TextBox),
форм параметров (**dxForm** с автогенерацией из JSON Schema блока — §6),
гридов сценариев/запусков (**dxDataGrid**), селекторов, чекбоксов, табов.
Это сохраняет «DevExpress/DevExtreme-клиент» как каркас UI (§6/§8) при
контролируемом канвасе.

## Лицензия DevExtreme («нет лицензии — добавлю позже»)

- Пакеты `devextreme@26.2.3` / `devextreme-react@26.2.3` ставятся из публичного npm.
- Без ключа библиотека работает (trial-водяной знак) — клиент полностью функционален.
- Ключ подставляется позже БЕЗ правок кода (см. `client/src/devexpress-license.ts`):
  1. build-time: `VITE_DEVEXTREME_LICENSE=… npm run build` (или `client/.env.local`);
  2. runtime: localStorage `ff:dx-license` (UI: Настройки → «Ключ DevExtreme»).
- `DevExpress.config({ license })` вызывается в `initDevExtremeLicense()` при старте.

## Поставка

- Исходники: `client/` (Vite + React 19 + TypeScript strict).
- Сборка: `npm run build` → `client/dist` (коммитится как поставка SPA);
  CI-джоба `client` проверяет: `tsc --noEmit`, vitest (35+), `vite build`, Playwright e2e (4).
- Раздача: Gateway — `/app` (PhysicalFileProvider на `client/dist`), MVP `/editor` (ADR-0005) сохранён.
- Тесты: `src/**/*.test.ts` (vitest/jsdom) — DSL-модель, VisualGroups, pin-изоляция,
  schema→dxForm, undo/redo, i18n, REST-клиент; e2e `e2e/smoke.spec.ts` —
  загрузка, палитра, поиск, инспектор (route-mock /api/v1).

## Следствия

- SignalR `/hubs/runs` (Subscribe(runId) → `run-event`) — live-статусы узлов на канвасе.
- Pin data — клиентское хранение (localStorage, изоляция по workflowId); НЕ участвует
  в прод-запусках; подставляется в превью выражений и инспектор узла (§6 «Режим Тест»).
- Пагинация истории запусков — серверная (GET /api/v1/runs M6.0).
- Ограничение: тёмная тема и RTL — не в объёме M6.1; dxDiagram-миграция —
  отдельным ADR при появлении требований сверх §6.
