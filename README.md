# FlowForge — enterprise-платформа визуальной автоматизации (аналог n8n)

> **EN:** FlowForge is an enterprise-grade visual automation platform (an n8n functional analogue
> for on-prem enterprise): a node canvas, triggers, expressions, 202 blocks in 20 groups,
> LLM/hardware support — plus SSIS-level reliability (checkpoints, compensations, environments,
> execution catalog). Delivered through **M7**: M5 — all 202 catalog blocks at L2 + hardening
> (observability, security, HA saga, load); M6 — клиенты (DevExtreme SPA `/app`, MAUI);
> M7 — аутентификация Keycloak, блочный RBAC §13, панель управления.
> RU — рабочий язык проекта. Лицензия проекта — **Apache-2.0**.

|                   |                                                                                                                              |
| ----------------- | ---------------------------------------------------------------------------------------------------------------------------- |
| **Терминология**  | Node → **Блок**, Workflow → **Сценарий**, Execution → **Запуск (Run)**                                                        |
| **Безопасность (M7)** | Keycloak JWT Bearer (режимы `none`/`keycloak`/`test`), блочный RBAC §13 (таблица `role_access`, закрытый мир, deny-приоритет), панель управления `admin/` ([ADR-0008](docs/adr/ADR-0008-adminpanel-keycloak-rbac.md)), Keycloak-стенд (compose `--profile security`) |
| **Архитектура**   | 13 логических сервисов (co-host Gateway на M1+), Clean Architecture + SOLID, конвейер блока из 10 middleware (§12)            |
| **Реестр блоков** | [registry/block-catalog.json](registry/block-catalog.json): **202 блока / 20 групп — все реализованы (L2)** + CUSTOM-пример   |
| **DSL Сценария**  | [schemas/workflow-dsl.schema.json](schemas/workflow-dsl.schema.json) (JSON Schema draft 2020-12) + [примеры](schemas/examples/) |
| **Тесты**         | 13 тест-проектов, **525 тестов** (Release-прогон, PR #57–#59), CI: build + tests + валидация артефактов                                    |
| **Спецификация**  | [prompts/](prompts/): v3.1 (база) → v3.2 (+ раздел «20. Skills и Tools»)                                                      |

## Технологический стек

| Технология | Версия | Роль в платформе |
|---|---|---|
| .NET / C# | 10 (LTS) / 14 | рантайм и язык всех сервисов |
| ASP.NET Core | 10.0.16 | Minimal API `/api/v1`, SignalR-хабы, статический редактор, OpenAPI |
| Scalar.AspNetCore | 3.6.0 (MIT) | интерактивная документация API: **`/scalar`** ([ADR-0006](docs/adr/ADR-0006-scalar-api-reference.md)) |
| EF Core + Npgsql / Sqlite | 10.0.16 / 10.0.4 | durable-персистентность: runs, checkpoints, workflows, креды, аудит (PostgreSQL — прод, SQLite — dev по умолчанию) |
| OpenTelemetry | 1.22 | трейсы и метрики блоков/хоста → OTLP → collector → Prometheus/Grafana (§11) |
| Jint | 4.18.2 (BSD-2) | движок выражений `{{ … }}` в песочнице с лимитами CPU/RAM/рекурсии ([ADR-0003](docs/adr/ADR-0003-expression-engine.md)) |
| Polly | 8.5 | retry / circuit breaker / throttle / bulkhead в конвейере (§12-8) |
| Cronos | 0.13 (MIT) | cron-расписания шедулера TIM-01 (misfire/overlap) |
| Roslyn (CodeAnalysis.CSharp.Scripting) | 4.14 | SCR.CSharp — скриптовые блоки |
| RabbitMQ.Client / Confluent.Kafka / MQTTnet | 7.3 / 2.16 / 5.2 | MQ-блоки (продюсер/консьюмер/подписки) |
| StackExchange.Redis / MongoDB.Driver / MailKit / FluentFTP / SSH.NET / MinIO | актуальные 3.x/5.x | интеграционные блоки: кэш, NoSQL, почта, FTP/SFTP, S3 |
| SixLabors ImageSharp / Drawing | 3.1.12 / 2.1.7 | DOC-блоки: изображения, водяные знаки (Apache-2.0-ветка Split License) |
| PdfSharp / pdfpig / DocumentFormat.OpenXml / HtmlAgilityPack / SharpZipLib / QRCoder / ZXing | — | PDF, XLSX/DOCX, HTML-парсинг, ZIP/AES, QR/штрихкоды |
| PostgreSQL / RabbitMQ / Redis | 16 / 4 / 7 | dev-стенд инфраструктуры ([deploy/docker-compose.yml](deploy/docker-compose.yml)) |
| otel-collector / Prometheus / Grafana | 0.116 / 3.1 / 11.5 | стек наблюдаемости as code ([infra/observability](infra/observability/)) |
| k6 | — | нагрузочный профиль ([load/](load/)) |
| xunit + Microsoft.AspNetCore.Mvc.Testing | 2.9 / 10.0.16 | 525 тестов: юнит, интеграционные (WebApplicationFactory), архитектурные |
| python + jsonschema | 3.12+ | CI-валидация DSL/реестра ([scripts/validate_artifacts.py](scripts/validate_artifacts.py)) |

Лицензии сторонних библиотек обоснованы в [ADR](docs/adr/) (§15). Известные ограничения — [ниже](#известные-ограничения).

## Архитектура и поток вызова

Цветовая схема: 🔵 клиенты · 🟠 Gateway · 🟢 ядро · 🟣 блоки/внешние системы · 🩵 персистентность · 🟡 наблюдаемость.
Детальная версия (sequence жизненного цикла Run, таблица middleware, ссылки в код):
**[docs/architecture/call-flow.md](docs/architecture/call-flow.md)**.
Полное описание архитектуры, архитектурных/проектных паттернов и принципов:
**[docs/architecture/architecture-and-patterns.md](docs/architecture/architecture-and-patterns.md)**.

```mermaid
flowchart TB
    subgraph clients["Клиенты"]
        ED["Клиент /app<br/>DevExtreme SPA (M6)"]
        EDMVP["Редактор /editor<br/>канвас MVP"]
        SC["Scalar /scalar<br/>документация API"]
        API["API-потребитель"]
        CG["ChatGateway"]
        DA["DeviceAgent"]
    end

    subgraph gw["Gateway (co-host)"]
        REST["REST /api/v1"]
        HUB["SignalR /hubs/runs"]
        AHUB["SignalR /hubs/agents"]
        SCH["Шедулер TIM-01<br/>Cronos"]
    end

    subgraph core["Ядро исполнения"]
        RE["RunExecutor<br/>DAG · волны · resume"]
        BP["Конвейер §12<br/>10 middleware"]
        BLK["202 блока + CUSTOM"]
    end

    subgraph store["Персистентность"]
        BRS["BroadcastingRunStore"]
        DB[("SQLite / PostgreSQL<br/>runs · checkpoints")]
        CR["CredentialHub<br/>AES-GCM"]
    end

    EXT["Внешние системы<br/>HTTP · БД · MQ · LLM · HW"]
    OTEL["OTel → Prometheus → Grafana"]

    ED --> REST
    EDMVP --> REST
    ED -.->|live-статусы| HUB
    SC -.->|/openapi/v1.json| REST
    API --> REST
    CG --> REST
    DA <--> AHUB
    SCH --> RE
    REST -->|POST /runs → 202| RE
    RE --> BP --> BLK
    BLK --> EXT
    AHUB -.->|HW-команды| EXT
    RE -->|save после узла| BRS --> DB
    BRS -->|новые события| HUB
    REST --> CR
    BP -.-> OTEL

    classDef client fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef gateway fill:#ffedd5,stroke:#ea580c,color:#7c2d12
    classDef engine fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef block fill:#ede9fe,stroke:#7c3aed,color:#4c1d95
    classDef persist fill:#cffafe,stroke:#0891b2,color:#164e63
    classDef observ fill:#fef9c3,stroke:#ca8a04,color:#713f12

    class ED,SC,API,CG,DA client
    class REST,HUB,AHUB,SCH gateway
    class RE,BP engine
    class BLK,EXT block
    class BRS,DB,CR persist
    class OTEL observ
```

Ключевые свойства исполнения (§9, [ADR-0004](docs/adr/ADR-0004-durable-orchestration.md)):
чекпойнт после каждого узла, resume без дублей эффектов (IdempotencyStore + EffectJournal),
pause/resume/cancel, ветвление по портам, контейнеры SubWorkflow/TryCatchFinally/Retry.

## Карта репозитория

```text
prompts/               ТЗ-промпты: v3.1, v3.2-дополнение, changelog
docs/m0..m7/           Архитектура и отчёты этапов; docs/adr/ — ADR-0001..0009
docs/architecture/     Сквозной call-flow + архитектура/паттерны/принципы (Mermaid)
schemas/               Workflow DSL 1.0 + примеры сценариев (валидируются в CI)
client/               DevExtreme SPA-клиент (§6, ADR-0007): исходники + собранный dist (/app)
admin/                Панель управления M7 (ADR-0008): admin/server (OIDC+прокси+Keycloak Admin REST) + admin/client (React 19, dist коммитится)
src/clients/          Клиенты M6.2: FlowForge.ClientCore (net10.0) + FlowForge.Maui (Win/Android/iOS/macOS)
registry/              Каталог 202 блоков (20 групп, L2) + маркет блоков
src/                   FlowForge.sln (37 проектов):
  services/            13 сервисов; Gateway — co-host REST/SignalR/шедулер
  core/                GraphEngine (DAG, RunExecutor), Expressions (Jint)
  blocks/              Blocks.Std — 202 стандартных блока
  sdk/                 Blocks.Abstractions + Blocks.Sdk (конвейер §12)
  infra/               Persistence (EF Core), Storage, Credentials
  shared/              Contracts (RunState, MessageHeaders)
tests/                 13 тест-проектов (525 тестов)
examples/InnValidator/ Сторонний блок-расширение (CUSTOM.*) поверх Block SDK
deploy/                docker-compose dev-стенда: PG / RabbitMQ / Redis + Keycloak (профиль security)
infra/observability/   OTel collector + Prometheus + Grafana as code
load/                  k6-профиль нагрузки + smoke
scripts/               Валидация артефактов (python + jsonschema)
.agent/skills|tools/   Подсказки агенту: как делать этапы и какими инструментами
```

## Быстрый старт

Требуется .NET SDK 10+ (рантайм .NET 10). Инфраструктура для dev не обязательна —
Gateway по умолчанию работает на SQLite.

```bash
dotnet build src/FlowForge.sln
dotnet test src/FlowForge.sln                       # 525 тестов
dotnet run --project src/services/FlowForge.Gateway # http://localhost:5000
```

| URL | Что это |
|---|---|
| `http://localhost:5000/app` | **клиент M6** — DevExtreme SPA: канвас, палитра, dxForm из JSON Schema, запуски, креды ([ADR-0007](docs/adr/ADR-0007-client-devextreme-canvas.md)) |
| `src/clients/FlowForge.Maui` | **MAUI-клиент M6.2** — Win/Android/iOS/macCatalyst: сценарии, канвас, live-запуски, креды, RU/EN ([docs/m6](docs/m6/README.md)) |
| `http://localhost:5000/editor/index.html` | канвас редактора (MVP, [ADR-0005](docs/adr/ADR-0005-editor-canvas-mvp.md)) |
| `http://localhost:5000/scalar` | **Scalar UI** — интерактивная документация API (try-it-out) |
| `http://localhost:5000/openapi/v1.json` | OpenAPI-документ (§18-10) |
| `http://localhost:5000/api/v1/blocks` | каталог блоков runtime |
| `http://localhost:5100` | **панель управления M7** (матрица ролей, пользователи Keycloak — [admin/README.md](admin/README.md), ADR-0008) |
| `http://localhost:5000/healthz` | health-check |

Инфраструктура и наблюдаемость (Docker):

```bash
docker compose -f deploy/docker-compose.yml up -d                 # PG + RabbitMQ + Redis
docker compose -f infra/observability/docker-compose.yml up -d    # Grafana :3000 (admin/flowforge)
# Gateway с OTLP: OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318 (http/protobuf)
```

Нагрузка: `FLOWFORGE_BASE=http://localhost:5000 k6 run load/k6/runs.js`
Проверка артефактов (как в CI): `python scripts/validate_artifacts.py`

### Пример: запуск сценария через API

```bash
curl -X POST http://localhost:5000/api/v1/runs ^
  -H "Content-Type: application/json" ^
  -d "{\"workflowId\": \"wf-etl-invoice\", \"params\": {\"date\": \"2026-12-26\"}}"
# → 202 { runId } ; статус: GET /api/v1/runs/{runId} ; live: SignalR /hubs/runs
```

## REST API v1 (§14)

| Группа | Эндпоинты |
|---|---|
| Каталог | `GET /blocks` · `GET /health` |
| Проекты | `GET/POST /projects` |
| Сценарии | `GET/POST /workflows` · `GET/PUT /workflows/{id}` · `POST /workflows/{id}/activate` · `GET /workflows/{id}/export` · `POST /workflows/import` |
| Запуски | `POST /runs` (202 + runId) · `GET /runs/{id}` · `POST /runs/{id}/cancel` · `POST /runs/{id}/resume` · `POST /runs/{id}/events` |
| Формы/согласования | `GET/POST /forms/{wf}/{node}` · `GET/POST /approvals/{token}` |
| Креды (write-only §7) | `PUT /credentials/{id}` · `GET /credentials` (только метаданные) |
| RBAC-админ (M7) | `GET/PUT/DELETE /admin/roles/*` · `GET /admin/settings` · `GET /auth/whoami` (гварды роли admin) |
| Git-sync / шаблоны | `POST /sync/export` · `POST /sync/import` · `GET /templates` · `POST /templates/{id}/instantiate` |
| SignalR | `/hubs/runs` (события run.*/block.*) · `/hubs/agents` (DeviceAgent) |

Полная интерактивная документация — **`/scalar`**.

## Этапы (§17 ТЗ) — все завершены

| Этап   | Содержание                                                                                                                                      | Статус     |
| ------ | ----------------------------------------------------------------------------------------------------------------------------------------------- | ---------- |
| **M0** | Архитектура: C4, sequence, state machine, DSL Schema, реестр, solution, SDK + конвейер                                                          | **готово** |
| **M1** | Ядро parity: 45 блоков L2, редактор, выражения, триггеры, BinaryStore, CredentialHub, REST API v1                                               | **готово** |
| **M2** | Интеграции: SND/RCV/NET/MQ/AUN/AUZ, DB-группа 30 L2, OAuth2-брокер, формы/согласования, Git-sync                                                | **готово** |
| **M3** | LLM 16 L2, MCP-клиент, RAG, STT/TTS                                                                                                             | **готово** |
| **M4** | HW 10 L2, DeviceAgent, Python-sandbox, внешние пакеты                                                                                           | **готово** |
| **M5** | Все 202 L2, hardening (наблюдаемость/безопасность/сага), нагрузка smoke+k6, документация, финальный аудит §18 ([docs/m5](docs/m5/README.md))     | **готово** |
| **M6** | Клиенты: DevExtreme SPA `/app` (канвас, палитра, запуски, креды — ADR-0007), ClientCore + MAUI M6.2, формы/согласования persist в БД (`form_tickets`, ADR-0009) | **готово** |
| **M7** | Аутентификация Keycloak JWT, блочный RBAC §13, панель управления `admin/` (ADR-0008), Keycloak-стенд, миграции прод-БД (DB-15) — [docs/m7](docs/m7/README.md) | **готово** |

## Известные ограничения

- **Co-host Gateway (M1+)**: DB.*/NET.*/LLM.*/SND.*-блоки работают через реальные фабрики
  (`AdoDbProviderFactory`: SQLite/PostgreSQL; `PooledHttpClientFactory`) — mysql/mssql/oracle
  требуют подключения ADO-пакета у хоста (ошибка явная). Вынос в Workers-хост остаётся
  масштабным решением (§8).
- **Независимый аудит 2026-12-29** (пункт 7 плана M7): [отчёт](docs/m7/audit-independent-2026-12-29.md) —
  11/11 исправлений ревью подтверждены; находки аудита (4 критических, 11 высоких, 16 средних)
  **исправлены 2026-12-29** — состав и трассировка: [docs/m7/fixes-2026-12-29.md](docs/m7/fixes-2026-12-29.md);
  после фиксов — [повторная проверка](docs/m7/recheck-2026-12-29.md): исправления подтверждены
  27/27, новых критичных/высоких находок нет; отложенное (durable-reconcile EffectJournal,
  JSON-Schema входов, OIDC-refresh и др.) — в issues.
- **Actions на репо не выполнялись** у PR #48–#59 (check-runs пусты) — верификация локальными
  прогонами, эквивалентными джобам build.yml (см. [docs/m7](docs/m7/README.md)).
- **ImageSharp 3.1.x**: TIFF/ICC-advisories исправлены только в 3.2.0, которая вводит
  MSBuild-enforcement коммерческой лицензии SixLabors (Release-сборка требует ключ).
  Апгрейд — отдельное лицензионное решение (§15); DOC-блоки работают с доверенными изображениями.
- **Novell.Directory.Ldap 2.2.1** — пакет под .NET Framework (NU1701), используется LDAP-блоком AUN.
- **Sandbox** — изоляция уровня ОС (чистый env, temp-cwd, таймаут, RAM prlimit на Linux);
  контейнерная изоляция — следующий шаг (§9).
- Полная SLO-нагрузка/chaos-стенд и часть §18-критериев ограничены средой — честно
  зафиксировано в [аудите §18](docs/m5/audit_§18.md).

## Ритуал поставки (§20.2 v3.2)

`main` стабилен; работа в `feature/<этап>-<тема>`; конвейерные коммиты
(`feat(sdk): …`, `docs(m0): …`); PR = чек-лист приёмки; issue закрывается только через PR.
Полные правила: [AGENTS.md](AGENTS.md), [docs/adr/](docs/adr/), [.agent/skills](.agent/skills/README.md).
