# Нагрузочное тестирование FlowForge (§17 M5)

## Smoke-профиль (CI)
`tests/FlowForge.Gateway.Tests/LoadSmokeTests.cs` — 64 параллельных запуска
(8 воркеров × 8) через полный REST-стек (`WebApplicationFactory`): все раны
`Succeeded`, `runId` уникальны (изоляция), под щедрым CI-потолком 120 s.
Плюс параллельные раны разных сценариев (успех/плановый отказ) не смешиваются.

## Полный профиль — k6 (вне CI, против реального инстанса)
1. Поднять стек: `docker compose -f infra/observability/docker-compose.yml up -d`
   и Gateway: `FLOWFORGE_TENANT=default ASPNETCORE_URLS=http://localhost:5000 dotnet run --project src/services/FlowForge.Gateway`.
2. Создать сценарий нагрузки `wf-load` (POST `/api/v1/workflows`, DSL: `FLW.Start → FLW.NoOp`).
3. `FLOWFORGE_BASE=http://localhost:5000 FLOWFORGE_WORKFLOW=wf-load k6 run load/k6/runs.js`

Профиль: ramp 4→16 VU (1 мин), плато 16 VU × 2 мин, ramp-down. Пороги: p95 < 5 s,
HTTP-ошибок < 1%, незавершённых ранов < 10. Метрики Gateway (OTel) видны в
Grafana (`docker compose -f infra/observability/docker-compose.yml` → :3000).

## Chaos
Отказы зависимостей покрыты тестами движка: `FlakyBlock`-сценарии
(retryOnFail §1.4, таймауты, идемпотентность — `RunExecutorTests`), сага-откат —
`SagaCompensationTests` (M5.2c). Нагрузочная изоляция — выше (smoke).
