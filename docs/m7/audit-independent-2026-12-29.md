# Независимый аудит — 2026-12-29 (пункт 7 плана исправлений)

> **Статус исправлений**: K1–K4, B1–B12 (B4 — частично), 11/16 средних и часть низких —
> исправлены в тот же день, состав и трассировка: [fixes-2026-12-29.md](fixes-2026-12-29.md).
> Отложенное (durable-reconcile EffectJournal, JSON-Schema входов, OIDC-refresh и др.) — в issues.

Аудит `main @ 37edd65` (после PR #48–#59, включая follow-ups A–D и DB-15).
Метод: статический полный просмотр четырёх зон (Gateway/RBAC — 1127 строк Program.cs целиком;
панель + Keycloak + deploy; ядро GraphEngine/Expressions/SDK/Blocks.Std/инфраструктура;
клиенты + CI + скрипты), локальный прогон `scripts/validate_artifacts.py` (зелёный),
верификация счётчиков README по коду/реестру. Аудитор — внешний агент, .NET SDK вне среды
аудита: runtime-поведение оценено чтением кода, тесты не запускались. Ключевые критичные
находки перед публикацией перепроверены повторным чтением точных мест.

## Сводка

- **11/11 находок ревью 2026-12-28 реально исправлены** в коде (H2–H4, M1–M9) — таблица ниже.
- **Новые находки: 4 критических, 11 высоких, 16 средних**, ~12 низких/гигиена (таблицы ниже).
- **Гигиена**: в корне репозитория закоммичен ELF core-dump **64 МБ** (`core`, краш dotnet-процесса) —
  удаляется этим же PR; раздувает клон и CI-чекаты.
- Артефакты (реестр 202/20/45, DSL-схема, примеры, HW-сертификация, маркет) — **валидны**,
  `validate_artifacts.py` зелёный, счётчики README сходятся с кодом.

## Верификация исправлений ревью 2026-12-28 — 11/11

| Находка | Статус | Место |
|---|---|---|
| H2 секрет /internal | ✅ | Program.cs:916–936 (FixedTimeEquals, keycloak без секрета → 503) |
| H3 tenant/user-фильтрация /runs | ✅ | Program.cs:943 (`state.TenantId == tenantId && (IsAdmin(user) || state.UserId == user.Id)`) |
| H4 azp-allowlist | ✅ | Program.cs:89–90 |
| M1 try/catch вебхук | ✅ | Program.cs:1034–1036 |
| M2 RunCompletionWaiter | ✅ | Program.cs:1022,1050 |
| M3 SQL-пагинация /runs | ✅ | Program.cs:577; Stores.cs:60–62 (Skip/Take в SQL) |
| M4 кеш вебхук-маршрутов | ✅ | WebhookRouteCache.cs:29 (TTL 5 c, Invalidate в 6 эндпоинтах) |
| M5 TTL RBAC-кеша | ✅ | RbacAdmin.cs:185 (TTL 30 c) + эпоха MAX(UpdatedAt) (108–129) |
| M6 FormsSecret fail-fast | ✅ | Program.cs:189–191 (throw в Production) |
| M8 capability-гварды | ✅ | Program.cs:297,336,363,449 |
| M9 prod-предупреждения | ✅ | Program.cs:183–195 |

## Критические (новые)

| # | Находка | Где | Рекомендация |
|---|---|---|---|
| K1 | **Панель: `/admin/api/keycloak/*` без авторизации** — в keycloak-режиме UseAuthentication подключён, но ни один эндпоинт не имеет RequireAuthorization/фолбэк-политики: аноним перечисляет пользователей realm (email/роли) и назначает себе роль `admin` через сервисную учётку → полный обход OIDC | admin/server/Program.cs:62–176 (MapGet/Post/Delete 143,159,169) | `.RequireAuthorization()` + политика роли admin на все `/admin/api/*`; тест анонимного доступа |
| K2 | **DSL round-trip теряет данные**: `ToJson()` не сериализует `settings`, `vars`, `eventHandlers`, node-`policies` (timeout/retry/circuit-breaker); `DbWorkflowRepository.SaveAsync` сохраняет именно `ToJson()` → сценарий, сохранённый через API, при перезагрузке теряет maxConcurrency/executionTimeout/политики/переменные/event-handlers | src/core/FlowForge.GraphEngine/WorkflowModel.cs:22–58; Stores.cs:134 | включить секции в ToJson + round-trip тест против эталонных примеров schemas/examples |
| K3 | **SSRF-гвард обходится protocol-relative URI**: `Uri.TryCreate(path, UriKind.Absolute)` не ловит `//evil.com/x` — относительный URI, который HttpClient резолвит в чужой хост (замена authority), Bearer-токен уезжает наружу; `%2F%2F`-кодировка — тот же эффект после декодирования роутингом | admin/server/Program.cs:108 | отвергать ведущие `//`, `/../` и `:`; резолв `new Uri(new Uri(gatewayBase+"/api/v1/"), path)` + сверка authority |
| K4 | **AgentHub анонимен**: `[AllowAnonymous]`, маппинг без RequireAuthorization — аноним регистрируется как DeviceAgent, перехватывает `ExecuteCommand` (печать/скан/USB-команды уходят злоумышленнику), подменяет `Result` чужих команд | src/services/FlowForge.Gateway/AgentHub.cs:11; Program.cs:817 | токен/сертификат агента в `Register` + авторизация хаба |

## Высокие

| # | Находка | Где | Рекомендация |
|---|---|---|---|
| B1 | Секрет plaintext в outputs: SEC.GetSecret кладёт значение в item → `NodeRunState.Outputs` → `block_results.OutputsJson` в БД + тело вебхука в lastNode-режиме — нарушен инвариант «секреты не сериализуются» | Blocks.Std/SEC/SecurityBlocks.cs:331; RunStateMapper.cs:45 | редукт-маркер в outputs, значение — только в runtime-переменные |
| B2 | `$secrets.ref()` не подключён: `SecretResolver` не присваивается нигде в src → функция §2/§7 всегда бросает «резолвер не настроен» | ExpressionContext.cs:28; ExpressionEngine.cs:271–274 | подключить в ExpressionBridge к ICredentialHub |
| B3 | VariableScope не потокобезопасен при параллельных волнах: `Set` мутирует `Dictionary`, `Snapshot()` возвращает живой словарь; ForkRunScope не используется | GraphEngine/SupportTypes.cs:53–59 | ConcurrentDictionary + истинный снапшот |
| B4 | Durable write-only: ICheckpointStore/IEffectJournal имеют только write-методы; resume читает RunState, сохраняемый per-wave → крэш в середине волны повторяет все успешные узлы волны (дубли эффектов без idempotencyKey); reconcile по externalId — только комментарий | PipelinePorts.cs:9–44; RunExecutor.cs:79–117,206 | читать EffectJournal при resume + reconcile |
| B5 | Идемпотентность не атомарна: Get → execute → SetSucceeded; `SetPendingAsync` никем не вызывается — два параллельных run с одним ключом оба исполняют эффект | IdempotencyCacheMiddleware.cs:15–27 | атомарный claim (INSERT pending ON CONFLICT) |
| B6 | NET/DB-зависимые блоки мертвы в co-host: Gateway регистрирует `ThrowingDbFactory`/`ThrowingHttpFactory` — DB.*, NET.*, SCR.Python/RunProcess, LLM.*, SND.Telegram, OPS.HealthCheck бросают «недоступны в M1» в единственном реальном хосте (Workers — скелет). Логика покрыта тестами с фейками, end-to-end в Gateway не работает | Gateway/Program.cs:144,163; DevPorts.cs:8–17 | реальные провайдеры или миграция на Workers-хост — фиксировать в README |
| B7 | Мастер-ключ кредов молча случайный: без `CredentialsMasterKeyBase64` ключ генерируется на процесс → после рестарта все креды в БД необратимо не расшифровываются (fail-fast, как у FormsSecret, отсутствует) | Stores.cs:372–374; InMemoryCredentialHub.cs:19–21 | fail-fast в Production |
| B8 | ChatGateway `/internal/sessions*` полностью без аутентификации: аноним читает историю чатов и инжектит сообщения; секрет H2 реализован асимметрично — HttpChatStores не шлёт `X-Internal-Token` | ChatGateway/Program.cs:94–155; HttpChatStores.cs:21 | симметричный InternalGuard |
| B9 | Production не fail-fast на `mode=test`: X-Test-User/X-Test-Roles — имперсонация админа без предупреждения (проверяются только none/keycloak) | Gateway/Program.cs:180–196 | throw для test в Production |
| B10 | Токены клиентов: SPA — localStorage (`ff:settings`, без expiry/очистки по 401); MAUI — `Preferences` вместо `SecureStorage` (plaintext в SharedPreferences/NSUserDefaults) | client/src/state/settings.ts:34; Maui/AppState.cs:42 | память+refresh / httpOnly-cookie; SecureStorage |
| B11 | Редактор SPA теряет поля DSL при сохранении: toDsl отбрасывает корневые params/vars/settings/environments/eventHandlers и node-политики; поле рёбер `expr` не существует в схеме (additionalProperties:false) — экспорт из редактора невалиден против собственной схемы | client/src/dsl/model.ts:49–74; types.ts:72; зеркально DslModel.cs | сохранять исходный DSL + мержить изменённое; синхронизировать поле рёбра со схемой |
| B12 | CI supply-chain: все actions по mutable-тегам, promtool `curl | tar` без контрольной суммы, `pip install jsonschema` без версий, `--no-audit` | .github/workflows/build.yml:14–44 | пины по SHA, sha256 promtool, версии, вернуть audit |

## Средние

| # | Находка | Где |
|---|---|---|
| S1 | Роли из `resource_access` **любого** клиента realm разворачиваются в ClaimTypes.Role — роль `admin` постороннего приложения даёт платформенный админ | RbacAdmin.cs:534–539 |
| S2 | Path traversal в git-sync: `metadata.id` без валидации → `Path.Combine(syncDirectory, $"{id}.json")` пишет вне каталога при `../../` | WorkflowModel.cs:103; Program.cs:373 |
| S3 | RunsHub анонимен: `Subscribe(runId)` без авторизации/проверки видимости run (runId публично выдаётся вебхуком) | RunsHub.cs:7 |
| S4 | Rate limiting отсутствует во всём src: анонимные `/webhooks/*`, `/forms/*`, `/approvals/*` запускают сценарии в цикле | Program.cs (grep AddRateLimiter = 0) |
| S5 | Ghost-run: `POST /runs` возвращает 202+runId до валидации DSL; исключение до первого SaveAsync → вечный 404 | Program.cs:502–517 |
| S6 | Validation-middleware фактически AlwaysValid: Gateway не переопределяет IBlockInputValidator — JSON Schema входов не проверяется | DevDefaults.cs:65–69 |
| S7 | Resume не пиннит версию сценария: GetAsync(WorkflowId, null) берёт CurrentVersion; state.WorkflowVersion не используется | RunExecutor.cs:87 |
| S8 | Часовой пояс расписаний: `TimeZoneInfo.Local` вместо `schedule.Timezone`; Timezone/ExecutionTimeoutMs парсятся, но не enforcement'ются | SchedulerHostedService.cs:95,101 |
| S9 | Прокси панели: полное буферирование ответа в памяти, входящий QueryString теряется, из заголовков ответа копируется только Content-Type (битый gzip при пересылке закодированного тела) | admin/server/Program.cs:134–139 |
| S10 | PUT /admin/roles без optimistic-concurrency: два админа — last-PUT-wins, без 409 | RbacAdmin.cs:443–474 |
| S11 | CI admin-client не сравнивает свежую сборку с committed dist — заявленный «гвард дрейфа» механизма не имеет (дрейф уже случался, чинился вручную в 9cddc6d) | build.yml:52–68 |
| S12 | KeycloakAdminClient: N+1 role-mappings (до 101 запроса), HttpClient без таймаута (дефолт 100 с), 404 роли → голый 500 | KeycloakAdminClient.cs:110–129 |
| S13 | OIDC SaveTokens без refresh: cookie 8 ч vs access_token ~5 мин — прокси начнёт 401 задолго до конца сессии | admin/server/Program.cs:46 |
| S14 | EnsureCreated без ретраев — стартовая гонка с PostgreSQL в compose | Gateway/Program.cs:202 |
| S15 | e2e — 4 мок-смоука (без сохранения/SignalR/401); k6-порог `count<10` абсолютный (не масштабируется с VU) | client/e2e/smoke.spec.ts; load/k6/runs.js |
| S16 | RunEventBroadcaster._published не очищается по завершённым run (бесконечный рост); DbFormTicketStore — read-modify-write без транзакции (двойной consume голоса между репликами) | RunEventBroadcaster.cs:44; DbFormTicketStore.cs:121–125 |

## Низкие (гигиена, сжато)

Logout без end_session_endpoint (SSO жив); пересылка hop-by-hop заголовков в прокси; index.html без Cache-Control; `directAccessGrantsEnabled` в dev-realm (пометить «прод — выключать»); двойной подсчёт кворума form_tickets при гонке; `/templates` — null-forgiving `!` → NRE; `ParseWorkflow`/`/expressions/evaluate` отдают сырой `ex.Message`; TenantId из body спуфится (none-режим); `GET /credentials` без гварда canManageCredentials; MAUI HttpClient без таймаутов/ретраев и cleartext `http://` (Android-манифест отсутствует, CI собирает только windows-голову); tsconfig `noUnusedLocals: false`; `window.prompt` в редакторе; поллинг RunPanel не останавливается на терминальном статусе; `ListAsync` — полная выборка + N+1 в других сайтах вызова; `BasicHttpClientFactory` = `new HttpClient()` без пула; RabbitMQ-брокер — соединение на каждый publish; ForwardedHeaders не настроены.

## Подтверждённые цифры и утверждения README

| Утверждение | Факт |
|---|---|
| 202 блока / 20 групп, все L2 | ✅ реестр + валидатор (группы: DB 30, FLW 22, ETL 18, LLM 16, NET 10, HW 10, DOC 12, FS 12, SND 9, AUN 9, RCV 8, SEC 7, SCR 6, MQ 6, ZIP 6, OPS 5, INT 5, TIM 4, VAR 4, AUZ 3) |
| m1-блоки = 45; runtime 203 (202 + CUSTOM) | ✅ валидатор |
| 37 проектов в sln (AdminPanel/MAUI вне sln) | ✅ |
| 525 тестов | ✅ по коду: 468 Fact + 57 InlineData-кейсов (14 Theory) |
| 13 тест-проектов; vitest 35 (client) + 15 (admin) | ✅ |
| Примеры DSL валидны против схемы | ✅ валидатор зелёный |
| MAUI «Win/Android/iOS/macCatalyst» | ⚠️ CI и репо содержат только windows-голову (нет Platforms/AndroidManifest) — 3 из 4 платформ неверифицированы |
| «CI: build + tests + валидация» | ⚠️ Actions на репо не выполнялись (check-runs пусты у PR #48–#59) — прогон локальный, «как-CI» |
| «чекпойнт после каждого узла, resume без дублей эффектов» | ⚠️ фактически сохранение per-wave; EffectJournal write-only (B4) |
| «§12-5 Validation — JSON Schema входов» | ⚠️ AlwaysValid в Gateway (S6) |

## Дорожная карта (приоритет)

1. **Безопасность панели и хабов**: K1 (RequireAuthorization), K3 (SSRF `//`), K4 (AgentHub), B8 (ChatGateway internal), B9 (test-режим в прод).
2. **Целостность данных**: K2 (DSL round-trip), B1 (секреты в outputs), B7 (мастер-ключ fail-fast), S2 (traversal).
3. **Durable-гарантии**: B4–B5 (чтение EffectJournal + атомарный claim), S7 (версия сценария).
4. **Клиенты**: B10–B11 (токены и потеря DSL-полей), S13 (refresh).
5. **Эксплуатация**: B6 (реальные провайдеры NET/DB в хосте), S4 (rate limiting), S8 (timezone), S14 (ретраи EnsureCreated), S11 (dist-гвард в CI), B12 (supply-chain пины).
