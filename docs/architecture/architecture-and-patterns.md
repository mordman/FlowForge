# FlowForge — Архитектура, паттерны и принципы проектирования

> **EN:** Full architecture description of the platform: component structure, architectural
> patterns, design (GoF) patterns and software-engineering principles — each grounded in the
> actual code paths of this repository. Terminology: **Блок**, **Сценарий**, **Запуск (Run)**.
> Актуально для `main @ 4dbdb26` (после PR #48–#62: M7 + независимый аудит 2026-12-29 + его
> исправления). Диаграммы потоков вызова — отдельным документом:
> [call-flow.md](call-flow.md).

## 1. Система в двух абзацах

FlowForge — enterprise-платформа визуальной автоматизации (on-prem аналог n8n): сценарии
собираются из готовых **блоков** на канвасе, хранятся как декларативные **DSL**-документы
(JSON Schema draft 2020-12, ADR-0002) и исполняются **durable**-движком графа — с
чекпойнтами после каждого узла, resume без дублей эффектов, ветвлением по портам и
контейнерами (SubWorkflow/TryCatchFinally/Retry). Платформа самодостаточна для старта
(один Gateway + SQLite), но рассчитана на промышленную эксплуатацию: PostgreSQL, Keycloak
JWT + блочный RBAC (§13), OpenTelemetry, администрирование через панель управления.

Целевая аудитория — три роли. **Интегратор автоматизации** собирает сценарии на канвасе
(SPA-клиент или MAUI) из 202 стандартных блоков 20 групп (ETL, БД, HTTP, MQ, LLM, документы,
файлы, аппаратный доступ…). **Администратор платформы** управляет ролями и доступами к
блокам через панель (Keycloak + матрица role_access), не трогая код. **Сторонний
разработчик** расширяет платформу собственными блоками `CUSTOM.*` поверх Block SDK
(`examples/InnValidator/`), не форкая ядро.

## 2. Компонентная архитектура

Solution `src/FlowForge.sln` — **37 проектов** (24 продакшн + 13 тестовых; AdminPanel и MAUI
вне sln). Слои изолированы проектами и пакетными ссылками «сверху вниз»:

```mermaid
flowchart TB
    subgraph pres["Презентация (хосты и клиенты)"]
        GW["FlowForge.Gateway<br/>co-host: REST /api/v1 · SignalR · Scheduler"]
        ADM["admin/server (AdminPanel)<br/>OIDC + прокси → Gateway"]
        CGW["FlowForge.ChatGateway"]
        DAG["FlowForge.DeviceAgent"]
        SPA["client/ DevExtreme SPA · admin/client React · src/clients/ MAUI"]
    end
    subgraph app["Прикладной слой"]
        GE["FlowForge.GraphEngine<br/>RunExecutor: DAG · волны · resume"]
        SDK["FlowForge.Blocks.Sdk<br/>конвейер §12 · BlockRegistry"]
        CLT["FlowForge.ClientCore<br/>канвас ⇄ DSL (зеркало TS)"]
    end
    subgraph dom["Домен"]
        ABS["FlowForge.Blocks.Abstractions<br/>IBlock · порты PipelinePorts"]
        EXP["FlowForge.Expressions<br/>Jint-песочница §2"]
        CON["FlowForge.Contracts<br/>RunState · MessageHeaders"]
    end
    subgraph infra["Инфраструктура"]
        PER["FlowForge.Persistence (EF Core)"]
        CRS["FlowForge.Credentials (AES-GCM)"]
        STO["FlowForge.Storage (IFileStorage)"]
        BLK["FlowForge.Blocks.Std<br/>202 блока / 20 групп"]
    end
    DB[("SQLite / PostgreSQL")]
    KC["Keycloak · RabbitMQ · Redis · LLM · SMTP · HW"]
    pres --> app --> dom
    app --> infra --> dom
    infra --> DB
    BLK --> KC
```

| Слой | Проекты | Ответственность |
|---|---|---|
| Презентация | `services/Gateway`, `admin/server`, `services/ChatGateway`, `services/DeviceAgent`, SPA/React/MAUI-клиенты | транспорт, аутентификация, хостинг |
| Прикладной | `core/GraphEngine`, `sdk/Blocks.Sdk`, `clients/ClientCore` | исполнение сценария, конвейер, редактирование |
| Домен | `sdk/Blocks.Abstractions`, `core/Expressions`, `shared/Contracts` | контракты блока и портов, выражения, типы состояний |
| Инфраструктура | `infra/Persistence`, `infra/Credentials`, `infra/Storage`, `blocks/Blocks.Std` | хранение, шифрование кредов, файлы, реализация блоков |

В `src/services/` декларированы **13 сервисов**; сегодня runtime-реализованы три
(`Gateway` — co-host всего M1–M7, `ChatGateway` — чаты, `DeviceAgent` — reverse-tunnel
к аппаратуре). Остальные (`Orchestrator`, `Scheduler`, `Workers`, `Sandbox`, `Designer`,
`Connectors`, `Identity`, `Audit`, `CredentialHub`, `BinaryStore`) — скелеты с контрактами:
границы будущей декомпозиции (см. §3.1).

## 3. Архитектурные паттерны

### 3.1 Модульный монолит с сервисными границами (Modular Monolith)

Платформа поставляется одним процессом Gateway (co-host §8: REST + SignalR + шедулер +
движок в in-process), но внутренне разделена на модули с явными контрактами: `Blocks.Sdk`
(конвейер), `GraphEngine` (исполнение), `Persistence` (сторы) — связаны только через
интерфейсы абстракций. Сервисные проекты `src/services/` фиксируют будущие линии разреза:
`ChatGateway` уже выделен и общается с Gateway через HTTP-контракты `HttpChatStores` →
`/internal/*` (сервисный токен `X-Internal-Token`). Это осознанный компромисс: простой
dev-старт (один процесс, SQLite) без потери пути к масштабированию — «модульный монолит,
готовый к extraction».

### 3.2 Слоистая архитектура (Layered / N-tier)

Четыре слоя (таблица §2) с зависимостями строго вниз: презентация → прикладной → домен,
инфраструктура реализует доменные порты. Правило проходит сквозной проверкой: `GraphEngine`
не ссылается на EF Core (только на `IRunStore`), `Blocks.Std` не знает про Gateway.
См. также принципы инверсии зависимостей — §6, буква D.

### 3.3 Порты и адаптеры (Hexagonal Architecture)

Ядро (движок, конвейер) изолировано от мира набором **портов** — интерфейсов в
`sdk/FlowForge.Blocks.Abstractions/PipelinePorts.cs` и смежных:

| Порт | Адаптер (реализация) |
|---|---|
| `ICheckpointStore`, `IEffectJournal`, `IIdempotencyStore`, `IAuditSink` | `Db*Store` (EF Core, `infra/Persistence/Stores.cs`), dev: `DevNull*` |
| `ICredentialResolver` | `DbCredentialHub` (AES-GCM, `infra/Credentials`) |
| `IDbProviderFactory` | `AdoDbProviderFactory` (SQLite/PG, `services/Gateway/DevPorts.cs`) |
| `IHttpClientFactory` (блоки) | `PooledHttpClientFactory` (пул `System.Net.Http`) |
| `IFileStorage`, `IBinaryStore` | `FlowForge.Storage` (корень хранилища, дедуп/TTL) |
| `IChatSessionStore`, `IChatNotifier`, `IVectorStore`, `IFormTicketStore`, `IHardwareGateway` | HTTP-адаптеры на ChatGateway, `DbFormTicketStore`, `AgentHardwareGateway` |
| `IPermissionEvaluator`, `IBlockInputValidator` | `AllowAllPermissionEvaluator`, `AlwaysValidValidator` (dev-фолбэки) |

Тесты подставляют fake-порты (SQLite real + fake-ADO, `MemoryFiles`), поэтому ядро
покрыто тестами без инфраструктуры.

### 3.4 API Gateway / Front Controller

`FlowForge.Gateway` — единственная публичная граница: REST `/api/v1` (§14), SignalR
`/hubs/runs`, `/hubs/agent`, OpenAPI `/openapi/v1.json` + Scalar `/scalar`. Сквозные задачи
решаются на границе один раз: JWT-валидация (keycloak), CORS, rate limiting публичных
поверхностей (S4), tenant/user-фильтрация запусков (H3), вебхук-маршрутизация с кешем
(`WebhookRouteCache`). Внутренняя поверхность `/internal/*` закрыта сервисным токеном.

### 3.5 Pipeline / Chain of Responsibility

Каждый вызов блока проходит через **конвейер из 10 middleware** (§12,
`sdk/Blocks.Sdk/BlockPipeline.cs`, канонический порядок — `UseDefaults()`,
изменение порядка = ADR):

```
CorrelationLogging → MetricsTracing → Audit → Permission → Validation
→ IdempotencyCache → Timeout → Resilience (Polly) → EffectJournalOutbox → Checkpoint
```

Middleware оборачивают блок декораторами (`BlockDelegate` — делегат следующего звена),
сам блок — терминальное звено. Каждое звено решает одну сквозную задачу (лог-корреляция,
OTel-метрики, аудит-события, RBAC-гвард, валидация входа, дедупликация, таймаут,
retry/circuit-breaker/throttle/bulkhead, журнал эффектов, чекпойнт). Порядок тестируется
архитектурным тестом против `BlockPipelineOrder.CanonicalNames`.

### 3.6 Плагинная архитектура / Module Pattern (Block SDK)

202 блока — плагины: класс реализует `IBlock`, декорируется `[Block("SEC.GetSecret", "1.0.0",
Category="SEC", …)]` со встроенной JSON Schema входа, регистрируется
`services.AddBlock<T>()` и попадает в `BlockRegistry` (реестр по `TypeId`).
`examples/InnValidator/` — сторонний блок `CUSTOM.InnValidator`, подключаемый без правок
ядра. Каталог блоков — артефакт `registry/block-catalog.json` (валидируется в CI
`scripts/validate_artifacts.py`).

### 3.7 Репозиторий + Unit of Work

Доступ к хранилищу — через сторы-репозитории: `IRunStore`, `IWorkflowRepository`,
`IIdempotencyStore`… Реализации EF Core (`DbRunStore` в `infra/Persistence/Stores.cs`);
`SaveAsync` фиксирует агрегат `RunState` (state + node-состояния + лог) одним вызовом.
Чтение списков — SQL-пагинацией (`PageAsync`, follow-up B M3), не в память.

### 3.8 Событийная архитектура (Event-Driven)

Три вектора событий: (1) **live-обновления UI** — декоратор `BroadcastingRunStore`
(`services/Gateway`) публикует события `run.* / block.*` через `RunEventBroadcaster` →
SignalR `/hubs/runs` — клиент не поллит; (2) **eventHandlers DSL** (§1) — декларативные
реакции сценария (`workflowCompleted` → запуск вложенного сценария/вебхука); (3)
**инвалидация кеша между репликами** — «pub/sub» через БД-эпоху `MAX(UpdatedAt)` по
`role_access` (ADR-0009): реплики сходятся ≤5 с без брокера.

### 3.9 Durable Execution / Orchestrator- Saga-стиль

ADR-0004: собственная state machine поверх реляционной БД. `RunState` (статус run, узлов,
переменные, лог) сохраняется **после каждого узла** (B4-фикс 2026-12-29) — крэш-рестарт
продолжает с последнего узла, а не с волны. Эффекты сторонних систем защищены
двухслотой: атомарный claim `IIdempotencyStore.TryClaimAsync` (INSERT-если-свободен) +
`IEffectJournal` (журнал эффектов). Поддержаны pause/resume/cancel, контейнеры и
расписания (`SchedulerHostedService`, Cronos, TZ-корректные — S8).

### 3.10 BFF (Backend-for-Frontend)

`admin/server` — BFF панели управления: OIDC Authorization Code + PKCE против Keycloak
(httpOnly-cookie 8 ч), прокси `/admin/api/gateway/**` → Gateway с переносом access-токена,
Keycloak Admin REST через сервисную учётку. Панель не хранит JWT в браузере (B10-фикс:
SPA-токены в sessionStorage с очисткой по 401, MAUI — SecureStorage).

### 3.11 Мультитенантность

`TenantId` — ключ всех сторoв и кешей; фильтрация видимости запусков — «свой тенант +
свой UserId либо админ» (H3). RBAC-политики (`role_access`) — на (тенант × роль).

### 3.12 Health Endpoint Monitoring и Observability

`/healthz` на каждом сервисе; OTel-трейсы/метрики собираются middleware конвейера
(`MetricsTracingMiddleware`, §11) → OTLP → collector → Prometheus/Grafana as code
(`infra/observability/`). Health-блок `DB.DbHealthCheck` доступен и как блок сценария.

## 4. Проектные паттерны (GoF и канонические)

| Паттерн | Реализация в коде |
|---|---|
| **Decorator** | конвейер middleware вокруг `IBlock`; `BroadcastingRunStore` поверх `DbRunStore` (публикация при сохранении) |
| **Factory Method** | `IDbProviderFactory.Create(provider, cs)` → SQLite/PG; `PooledHttpClientFactory` поверх `IHttpClientFactory` |
| **Adapter** | `HttpChatStores` (ChatGateway HTTP → порты движка), `KeycloakAdminClient` (Keycloak REST → панель), `ExpressionBridge` (BlockContext → ExpressionContext) |
| **Facade** | `ExpressionBridge.Context()` — один вход в выражения §2; `RbacAdmin` — поверхность ролей поверх `RoleAccessStore` |
| **Strategy** | `DbDialect` (SQLite/PG/… — диалекты SQL в DB-группе), режимы аутентификации `none/keycloak/test`, `onError`-политики узлов |
| **Template Method** | `RunExecutor.ExecuteNodeAsync` — каркас (статус → таймаут → пайплайн → фиксация состояния → диспетчеризация), блок подставляет только `ExecuteAsync` |
| **Observer / Pub-Sub** | `RunEventBroadcaster` (SignalR), `eventHandlers` DSL, БД-эпоха инвалидации RBAC-кеша |
| **Registry** | `BlockRegistry.Resolve(typeId)` — 202 + CUSTOM; артефакт `registry/block-catalog.json` |
| **Builder** | `BlockPipelineBuilder.Use<T>()` / `UseDefaults()`; парсинг DSL → `WorkflowDefinition` |
| **Null Object** | dev-фолбэки портов: `DevNullCheckpointStore`, `AllowAllPermissionEvaluator`, `AlwaysValidValidator`, `DevNullAuditSink` (`sdk/Blocks.Sdk/DevDefaults.cs`) |
| **Proxy** | прокси панели `admin/server` (стриминг, hop-by-hop-фильтр, SSRF-гвард K3) |
| **Memento** | `RunState` — снимок исполнения для resume; `Snapshot()` у `VariableScope` |
| **Flyweight / пул** | пул HTTP-соединений для NET-блоков; `WebhookRouteCache` (кеш маршрутов, TTL 5 с) |
| **Singleton (DI-lifetimes)** | блоки и реестр — singleton (stateless, thread-safe); middleware — transient; сторы — singleton через `DbContextOptions` |

## 5. Принципы разработки ПО (software engineering principles)

**SOLID** — по буквам, с привязкой к коду:

- **S (Single Responsibility)**: один блок = одна операция (`NET.HttpRequest`, `SND.EmailSend`,
  `SEC.GetSecret`); конвейер несёт сквозные задачи, а не блок; `admin/server` только
  транспортная логика панели, Gateway — единственный писатель `role_access` (ADR-0008).
- **O (Open/Closed)**: расширение = новый блок `CUSTOM.*` или новый middleware
  (`Use<T>()`) без правок ядра; движок не знает конкретных блоков — только `IBlock`.
- **L (Liskov Substitution)**: любой `IBlock` взаимозаменяем в конвейере и в тестах;
  fake-порты (DevNull/InMemory) соблюдают контракты реальных (Db) реализаций.
- **I (Interface Segregation)**: порты узкие и по-отдельности (`ICheckpointStore`,
  `IAuditSink`, `IPermissionEvaluator`) — движок зависит ровно от того, что исполняет.
- **D (Dependency Inversion)**: домен (GraphEngine/Blocks.Abstractions) объявляет
  интерфейсы, инфраструктура (Persistence/Credentials) их реализует; сборка — DI-контейнер
  MS.Extensions с `TryAdd`-семантикой (dev-фолбэки перекрываются прод-регистрациями).

**Прочие принципы платформы:**

| Принцип | Воплощение |
|---|---|
| **Secure by default / fail-fast** | Production без `CredentialsMasterKeyBase64` / `FormsSecret` / `InternalSharedSecret` / с `Mode=test` — сервис не стартует (B7/B9/M6/B8) |
| **Least privilege** | RBAC §13: 5 дефолтных ролей, deny-приоритет, capability-гварды (canRun/canEdit/canManageCredentials), azp-allowlist токенов (H4) |
| **Defense in depth** | слои защиты на одном пути: JSON-Schema DSL → RBAC-гвард → permission-middleware → SSRF-гвард прокси → сервисный токен /internal → редукция секретов в outputs (B1) |
| **DRY** | канонический конвейер один для 202 блоков; DbDialect-диспетчер для диалектных SQL; DSL-модель зеркально описана один раз в TS и ClientCore (с паритетным тестом) |
| **KISS / YAGNI** | dev-режимы `none` без Keycloak; EnsureCreated вместо тяжёлых миграций (SQL-скрипты DB-15 — только для существующих прод-БД); YARP-разрез M2 не сделан, пока не нужен |
| **Convention over Configuration** | `[Block]`-атрибут + `AddBlock<T>` + автосбор реестра; схемы входов блоков объявлены в том же файле блока |
| **Contract-first** | DSL = JSON Schema draft 2020-12 (валидатор в CI), OpenAPI `/openapi/v1.json`, артефакты реестра проверяются `validate_artifacts.py` на каждом PR |
| **Graceful degradation** | идемпотентность: проигравший claim ждёт исхода (30 с), затем fail-open — финальная дедупликация в EffectJournal |
| **Observability first** | correlation-id сквозь всю цепочку (CorrelationLogging), OTel-метрики блока до внешних систем, аудит-события `OPS.AuditEvent` как блок |
| **Честность артефактов** | счётчики README сверяются с кодом; невыполненное фиксируется как ограничение/issue, а не замалчивается |

## 6. Поток выполнения сценария (кратко)

Полные диаграммы — [call-flow.md](call-flow.md). Последовательность:
запуск (REST POST `/runs` / вебхук / cron / чат) → RBAC-гварды и валидация DSL → `202 + runId`
→ `RunExecutor` строит волны DAG (параллельность `maxConcurrency`, группы) → каждый узел:
конвейер §12 (10 middleware) → `IBlock.ExecuteAsync` → `BlockResult` по портам →
диспетчеризация портам рёбер (`expr`/`condition`) → **save RunState после каждого узла**
→ терминальный статус → события в SignalR + eventHandlers. Внешние эффекты (HTTP, БД,
почта, MQ) — на блоках, с таймаутом/ретраями/Polly-политиками и журналом эффектов.

Примеры сценариев: `schemas/examples/01-etl-invoice-daily.workflow.json` (ETL счетов:
cron → чтение CSV → валидация ИНН → запись БД → Telegram),
`02-error-handler.workflow.json` (обработка ошибок: email + аудит),
`03-inn-gate.workflow.json` (гейт с CUSTOM.InnValidator). Быстрый старт и curl-сессия —
README §«Быстрый старт».

## 7. Модель данных и безопасность

**Хранение**: EF Core; 20+ таблиц (`runs`, `block_results`, `checkpoints`,
`effect_journal`, `idempotency`, `workflows`, `credentials`, `role_access`,
`form_tickets`, `schema_migrations`…); SQLite (dev) / PostgreSQL (prod); `EnsureCreated`
+ идемпотентные SQL-миграции для существующих прод-БД (`docs/m7/db15-migrations-2026-12-29.md`).

**Безопасность** — три режима аутентификации (`none` dev / `keycloak` prod / `test` CI):
Keycloak JWT Bearer c `MapInboundClaims=false`, роли из `realm_access`/`resource_access`
только клиентов платформы (S1) и azp-allowlist (H4); блочный RBAC §13 (deny-приоритет,
кеш 30 с + БД-эпоха); панель — OIDC+PKCE cookie с политикой `panel-admin`; сервисные
поверхности — симметричный `X-Internal-Token` (Gateway↔ChatGateway); агенты —
авторизованный хаб + статический `AgentToken` (K4); креды — AES-GCM с мастер-ключом,
значения секретов не сериализуются (`[REDACTED:field]`, B1); публичные вебхуки/формы —
rate limit 120 req/мин на IP (S4).

**Тестирование**: 13 тест-проектов, ~525 тестов — юнит с fake-портами (без мок-фреймворков,
только свои fake-классы), интеграционные на `WebApplicationFactory`, архитектурные
(порядок конвейера против канона §12), валидация DSL/реестра в CI (python + jsonschema).

## 8. Точки расширения

1. **Новый блок**: класс `IBlock` + `[Block("CUSTOM.X", …)]` + `AddBlock<T>()` в хосте —
   сразу в реестре, канвасе и под RBAC (см. `examples/InnValidator/InnValidatorBlock.cs`).
2. **Новое звено конвейера**: класс `IBlockMiddleware` + `AddBlockPipeline(p => p.Use<T>())`
   (изменение канонического порядка — ADR).
3. **Новый адаптер хранилища/инфраструктуры**: реализация порта в `infra/` или сервисном
   проекте + DI-override через `Replace/TryAdd`.
4. **Новое клиентское приложение**: поверх `ClientCore` (канвас ⇄ DSL) и REST/SignalR API.

## 9. Ссылки

- README платформы: стек, счётчики, быстрый старт, ограничения.
- Диаграммы вызовов: [call-flow.md](call-flow.md); решения с обоснованиями: [ADR-0001..0009](../adr/README.md).
- Аудит и исправления: [аудит 2026-12-29](../m7/audit-independent-2026-12-29.md),
  [исправления](../m7/fixes-2026-12-29.md), [повторная проверка](../m7/recheck-2026-12-29.md).
- DSL-схема: `schemas/workflow-dsl.schema.json`; каталог блоков: `registry/block-catalog.json`.
