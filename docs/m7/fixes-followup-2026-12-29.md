# Фиксы-follow-up по аудиту 2026-12-29 (S6, S13, B4-полный, низкие)

Закрывает остаточный долг из [recheck-2026-12-29.md](recheck-2026-12-29.md) §«Остаточный долг».
Верификация этого цикла — **не «как-CI»-заявление, а реальный локальный прогон в среде с
.NET SDK 10.0.405**: `dotnet build src/FlowForge.sln` — 0 ошибок; `dotnet test` —
**541/541** (13 проектов; было 526: +2 GraphEngine, +1 Persistence, +12 Gateway);
client — `tsc --noEmit`, `vitest 36/36`,
`vite build` (dist пересобран и закоммичен); `python scripts/validate_artifacts.py` — зелёный.
Actions на репо по-прежнему не выполняются — прогон эквивалентен джобам build.yml.

## Состав фиксов

| # | Исправление | Где |
|---|---|---|
| **B4-полный** | Журнал эффектов стал читаемым **outbox**: завершение эффекта пишет payload результата (сериализованный `BlockResult` — `BlockResultJson`), `RunExecutor.ResumeAsync` делает **reconcile** — узел в Running/Failed с завершённым эффектом не переисполняется, выходы восстанавливаются из записи и диспетчеризуются в буферы приёмников. Крэш «эффект есть — состояния нет» больше не дублирует сайд-эффект. Легаси-реализации `IEffectJournal` — через default-interface-методы (семантика не ломается) | `PipelinePorts.cs` (`EffectRecord`, `CompleteWithResultAsync`/`GetByRunAsync`), `EffectJournalOutboxMiddleware.cs`, `RunExecutor.cs` (`ReconcileInterruptedNodesAsync`), `Stores.cs` (`DbEffectJournal`), `BlockResultJson.cs` (Abstractions; идемпотентность переведена на общий сериализатор) |
| **B4-полный (схема)** | `effect_journal."ResultJson"` (nullable) — артефакт 001 перегенерирован (`FF_GEN_SCHEMA=1`), для существующих прод-БД — `Migrations/003_effect_journal_result_pg.sql` (идемпотентный `ADD COLUMN IF NOT EXISTS`; применяется **до** разворачивания новой сборки — EF пишет все маппинг-колонки) | `Migrations/003…`, `001…` (регенерация), `Migrations/README.md` |
| **S6** | `BlockConfigSchemaValidator` — реальная JSON-Schema валидация конфига узла против схемы блока (§12-5 перестал быть AlwaysValid): подмножество draft 2020-12, покрывающее все 202 схемы Blocks.Std (`type/properties/required/enum/minimum/maximum/pattern/items/minItems/additionalProperties:false`; `anyOf/$ref` в корпусе нет, встретив — fail-open). Регистрация в Gateway через `Replace` поверх dev-фолбэка | `Gateway/BlockConfigSchemaValidator.cs`, `Gateway/Program.cs` |
| **S13** | OIDC refresh в панели: scope `offline_access`; прокси на 401 от Gateway обновляет access_token по refresh_token (token-endpoint realm'а), обновляет токены в cookie-тикетe (`SignInAsync`) и повторяет запрос один раз; refresh недоступен → честный 401 (перелогин). Тело запроса буферируется (админ-поверхность — килобайты; стриминг ответа — S9 — сохранён) | `admin/server/Program.cs` (`SendThroughAsync`, `TokenRefresh.TryRefreshAsync`) |
| low | `/templates` NRE на кривом шаблоне — null-safe подсчёт узлов | `Gateway/Program.cs` |
| low | TenantId из body спуфился (даже в keycloak) — запись в «чужой» тенант, чтения H3-фильтруются по серверному `FlowForge:TenantId` → запуск навсегда невидим; теперь тенант запуска/чата — всегда конфиг хоста | `Gateway/Program.cs` (POST /runs, /internal/chat-runs) |
| low | `ForwardedHeaders` (X-Forwarded-For/Proto) за балансировщиком — опционально конфигом `ForwardedHeaders:Enabled=true` (dev-паритет не меняется). Нюанс .NET 10: `ForwardedHeadersOptions` переехала в `Microsoft.AspNetCore.Builder`, enum остался в `HttpOverrides` | `Gateway/Program.cs` |
| low | Logout панели завершает и SSO-сессию Keycloak: `end_session_endpoint` + `id_token_hint` + `post_logout_redirect_uri` (локальный SignOut убивал только cookie) | `admin/server/Program.cs` |
| low (отложена поставка) | RunPanel: поллинг `GET /runs/{id}` останавливается на терминальном статусе — фикс написан и проверен локально (vitest 36/36, dist пересобран), но **поставка требует пересборки dist через git-канал/Actions**: бандл ~2.8 МБ не проходит через API-пуш MCP, а git-учётки в среде нет — не создаём дрейф «источник без dist» (S11-гвард) | патч готов к следующему PR клиента: `poll`-колбэк очищает интервал и отписку при `TERMINAL.includes(s.status)` |
| S15 (частично) | k6-порог незавершённых ранов — относительный (`Rate`, `rate<0.02`) вместо абсолютного `count<10` (не масштабировался с VU) | `load/k6/runs.js` |

## Тесты (+16)

- `EffectReconcileTests` (GraphEngine): reconcile не переисполняет завершённый эффект
  (крэш-симуляция: узел Running + записи completed+payload → resume → `Executions == 1`,
  данные доходят в приёмник восстановленной диспетчеризацией; без completed-записи — честное
  переисполнение).
- `Migration_003_pg_adds_effect_journal_resultjson` (Persistence): легаси-схема без колонки —
  журнал нефункционален; после инкремента — outbox-payload roundtrip.
- `BlockConfigSchemaValidatorTests` (Gateway): 12 тестов — required/типы/enum/минимумы/
  additionalProperties/вложенность/items/минItems/pattern/fail-open по незнакомым ключам.

## Осталось (не покрыто этим PR)

S11 (включить Actions на репо — настройка GitHub, не код), S15-остаток (Playwright e2e:
сохранение/SignalR/401), MAUI (CI собирает только windows-голову; Android-манифест cleartext),
низкие: `window.prompt` в редакторе (UI-переделка), RabbitMQ-брокер соединение на publish,
`ListAsync` полная выборка в других местах, tsconfig `noUnusedLocals`, пометка
`directAccessGrantsEnabled` в dev-realm (прод — выключать). Полный контекст —
[fixes-2026-12-29.md](fixes-2026-12-29.md) §«Отложено».
