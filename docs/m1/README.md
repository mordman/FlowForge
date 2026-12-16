# M1 — Ядро parity (issue #4, milestone M1)

Скоуп этапа — Приложение А ТЗ: **45 блоков L2**, выражения, Orchestrator durable,
редактор MVP, триггеры, CredentialHub/BinaryStore basic, 3 эталонных сценария.

## План срезами (§20.2: этап = ветка = PR)

| Срез | Состав | Статус |
|---|---|---|
| **M1.1** | Движок выражений (Jint, песочница §2, 81 тест) + 23 блока (ETL-9, FLW-9, VAR-2, SCR-2, OPS-1) + runtime-реестр + `CUSTOM.InnValidator` + гайд | ✅ PR #6 |
| **M1.2** | 15 инфра-блоков (FS-5, ZIP-2, NET-01, SND-2, RCV-08, DB-4) + Storage (root-jail, sha256-дедуп, TTL-GC) + Credentials (write-only, AES-GCM) + канарейки §16 | ✅ PR #7 |
| **M1.3a** | **Движок графа** `FlowForge.GraphEngine`: DSL→DAG (топосорт, порты node:port, data/control-рёбра), планирование Batch, activation any/all (+missingBranchPolicy), itemMode perItem/allItems/executeOnce, onError → error-порт/onFailure, контейнеры движка (**FLW-05/07/08/09/10/11**) + **TIM-01** → **45/45 блоков L2**; durable Run (статусы, чекпойнты, события), cancel/pause/**resume**; $params и $('Узел') (.all()/.first()/.last()) | ✅ PR #8 |
| **M1.3b** | Персистентность: EF Core миграции (18 таблиц §14), PG-реализации IRunStore/IWorkflowRepository/BinaryStore/CredentialHub (per-tenant), Testcontainers-smoke | ⬜ |
| **M1.3c** | API M1 (14 эндпоинтов §14) + SignalR live-run; Scheduler (TIM-01 активация ≤ 5 с p95, misfire/overlap); сервис-хосты Orchestrator/Workers | ⬜ |
| **M1.4** | Редактор MVP (canvas, VisualGroups, формы, pin/retry-from-node, история); 3 эталонных сценария — **гейт M1** (§18.16) | ⬜ |

## Распределение 45 блоков L2 (все доставлены в M1.1–M1.3a)

- **M1.1 (23)**: ETL 01,02,03,04,07,08,15,16,17 · FLW 01,03,04,12,17,18,20,21,22 · VAR 01,02 · SCR 02,06 · OPS 01
- **M1.2 (15)**: FS 01,02,04,06,08 · ZIP 01,02 · SND 01,02 · RCV 08 · NET 01 · DB 01,02,09,10
- **M1.3a (7)**: FLW 05 (ForEach), 07 (Parallel), 08 (Join), 09 (SubWorkflow), 10 (TryCatchFinally), 11 (Retry) · TIM 01 (CronTrigger)

## Контракты M1.3a (для M1.3b/M1.4)

- **Рёбра**: `from: "node:port"`; `type: data|control`; `condition: onSuccess|onFailure|onCompletion|expression`
  (M1.3a исполняет onSuccess/onFailure; onCompletion/expression — M1.3c). Data-порт `error` = локальная
  обработка ошибки (`onError: continueErrorOutput`), control-ребро с `onFailure` = активация без items.
- **activation**: `any` — первая партия запускает (партии конкатенируются в один вызов — упрощение M1.3a);
  `all` (умолчание для FLW.Merge/Join) — по партии с каждой ветви, мёртвая ветвь → маркер skipped
  (missingBranchPolicy `wait|skip|empty`).
- **itemMode**: `perItem` — движок вызывает блок на каждый item (изоляция ошибок), `allItems` — один вызов;
  `executeOnce` — первый item; `parallel: N` — ограниченный параллелизм perItem (ForEach).
- **Контейнеры** исполняются движком до конвейера (EngineConstructs): SubWorkflow (вложенный Run, глубина ≤ 5),
  TryCatchFinally (порты try/catch/finally; тела = BFS-регионы; тела должны быть дизъюнктны),
  Retry (регион от main-порта повторяется times×interval/backoff).
- **$('Узел')**: движок публикует `{ item: {json}, items: [{json}…] }` по id и title; `.all()/.first()/.last()`;
  плоский доступ из M1.1 сохранён. `$params` — из defaults+override запуска.
- **Durable**: чекпойнт узла при `checkpoint: true` (`run:{runId}/block:{nodeId}`, только refs §1.3);
  resume повторяет только Running/Failed узлы, буферы партий — в RunState; идемпотентность узла —
  `idempotencyKey` (выражение) через IdempotencyCache §12-6 (short-circuit по всем запускам).
- **Известные упрощения M1.3a**: activation=any конкатенирует партии; onCompletion/expression-рёбра
  и edge-condition expression не исполняются; тела контейнеров — дизъюнктные регионы; регионы Retry
  заканчиваются на стоках/Join; шедулинг in-memory (InMemoryRunStore/Repository — PG в M1.3b).
