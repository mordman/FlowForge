# M1 — Ядро parity (issue #4, milestone M1)

Скоуп этапа — Приложение А ТЗ (prompts/PROMPT_v3.1_FlowForge.md): **45 блоков L2**, выражения,
Orchestrator durable, редактор MVP, триггеры, CredentialHub/BinaryStore basic, 3 эталонных сценария.

## План срезами (§20.2: этап = ветка = PR)

| Срез | Состав | Статус |
|---|---|---|
| **M1.1** | Движок выражений (Jint 4.18.2, песочница §2, **81 тест-кейс**) + 23 самостоятельных блока (ETL-9, FLW-9, VAR-2, SCR-2, OPS-1) + runtime-реестр `BlockRegistry` + фикс `AddBlock<T>` + пример `CUSTOM.InnValidator` + гайд | ✅ PR #6 |
| **M1.2** | **15 инфра-блоков**: FS-01/02/04/06/08 (root-jail через `IFileStorage`), ZIP-01/02, NET-01 (auth из CredentialHub), SND-01/02 (SMTP-порт / Bot API), RCV-08, DB-01/02/09/10 (параметризация, анти-инъекция, upsert по провайдеру) + `infra/FlowForge.Storage` (LocalFileStorage + FsBinaryStore: sha256-дедуп, refCount, TTL-GC) + `infra/FlowForge.Credentials` (write-only, AES-GCM at rest, cred:// JIT) + секрет-канарейки | ✅ PR #7 |
| **M1.3** | Orchestrator durable: state machine Run, чекпойнты, resume/pause/cancel; контейнерные блоки FLW-05/07/08/09/10/11 (исполняются движком графа); TIM-01 CronTrigger + активация ≤ 5 с p95; миграции БД (18 таблиц); API M1 (14 эндпоинтов) + SignalR; сервисы BinaryStore/CredentialHub (PG, per-tenant); chaos resume | ⬜ |
| **M1.4** | Редактор MVP (canvas, toolbox, формы, выражения, VisualGroups, live-run, история, pin/retry-from-node); 3 эталонных сценария — **гейт M1** (§18.16); `$params`/$('Узел') из движка; кэш PrepareScript | ⬜ |

## Распределение 45 блоков M1 по срезам

- **M1.1 (23)**: ETL 01,02,03,04,07,08,15,16,17 · FLW 01,03,04,12,17,18,20,21,22 · VAR 01,02 · SCR 02,06 · OPS 01
- **M1.2 (15)**: FS 01,02,04,06,08 · ZIP 01,02 · SND 01,02 · RCV 08 · NET 01 · DB 01,02,09,10
- **M1.3 (7)**: FLW 05,07,08,09,10,11 (контейнеры движка графа) · TIM 01
- Итого 45; ещё 1 блок (§5.2) — пример `CUSTOM.InnValidator` (вне каталога, категория CUSTOM).

## Контракты M1.1 (для M1.2/M1.3)

- Ветви `FLW.Merge` помечаются полем `__branch` (branchField настраивается) — его ставит движок графа.
- `FLW.RespondToWebhook` кладёт дескриптор `__webhookResponse { statusCode, body }` на первый item —
  доставку выполняет оркестратор (§3.2: один ответ; поздний → 409/410).
- `OPS.Log` пишет `__log { level, message, at, runId, blockId }` — собирает конвейер/audit.
- `FLW.SplitInBatches` хранит курсор в run-переменных `__splitInBatches:{blockId}:cursor/accum`.
- `$params` и `$('Узел')` в выражениях заполняет движок графа (M1.3); в блоках M1.1 доступен `$vars`.

## Контракты M1.2 (для M1.3/M1.4)

- **FS/ZIP-блоки** работают через порт `IFileStorage` (root-jail, §4.1): пути относительные от корня;
  требуется `AddFlowForgeStorage(StorageOptions)` (infra/FlowForge.Storage).
- **BinaryStore**: ссылки вида `sha256:<hex>`; `PutAsync` — дедуп по sha256 с refCount; `DeleteAsync`
  декрементирует refCount, блоб убирает TTL-GC (`CollectGarbageAsync`, §1.3); per-tenant изоляция и S3 — сервис в M1.3.
- **CredentialHub** (write-only §7): значения шифруются AES-GCM at rest, наружу — только дескрипторы без полей;
  JIT-резолв `cred://{id}` в момент исполнения блока. Поля контрактов кредов: smtp → `host/port/userName/password/from`,
  telegram → `botToken`, db → `connectionString` (§4.14: строка подключения никогда не в DSL).
- **DB-блоки**: только параметризованные команды (`@p`), `maxRows` — guard от выгрузки всей таблицы,
  идентификаторы Upsert валидируются (анти-инъекция §4.14); строки подключения — только через CredentialHub.
- **RCV-08 HttpWebhook** в M1.2 — passthrough/payload; роутинг, активация и `webhook_routes` — движок M1.3.
- Секрет-канарейки (§16): значения кредов используются (SMTP-доставка, Authorization/Bearer, Bot API URL),
  но не появляются в item-выдачах блоков и листингах CredentialHub.
