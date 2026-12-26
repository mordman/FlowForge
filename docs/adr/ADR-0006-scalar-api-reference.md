# ADR-0006 — Интерактивная документация API: Scalar поверх OpenAPI

- **Статус:** принято (M5.4)
- **Дата:** 2026-12-26

## Контекст

§18-10 требует публикуемый OpenAPI-документ REST API. Документ уже генерируется
(`Microsoft.AspNetCore.OpenApi`, `GET /openapi/v1.json`, тест `OpenApiTests`), но «сырой» JSON
неудобен для чтения и ручного тестирования эндпоинтов: нужен интерактивный UI (try-it-out,
навигация по тегам, примеры запросов). Swagger UI — исторический стандарт, но его пакет
(`Swashbuckle.AspNetCore`) в ветке 10.x развивается медленно и тянет устаревшие зависимости;
современная альтернатива с активной поддержкой — Scalar.

## Решение

Использовать **Scalar.AspNetCore (лицензия MIT)** — endpoint `GET /scalar`
(`app.MapScalarApiReference()`), читающий тот же `/openapi/v1.json`.

Проверка лицензий (на дату ADR):
- **Scalar.AspNetCore** — MIT, полностью open-source (scalar/scalar, интеграция ASP.NET Core).
- **Microsoft.AspNetCore.OpenApi** — MIT; поднят до 10.0.16, чтобы транзитивный
  `Microsoft.OpenApi` был ≥ 2.13 (CVE-2026-49451, stack overflow на циклических `$ref`,
  исправлен в 2.7.5).

## Альтернативы

| Вариант | Почему нет |
|---|---|
| Swagger UI (Swashbuckle) | тяжелее, медленнее релизный цикл под .NET 10; лишний слой поверх уже имеющегося `Microsoft.AspNetCore.OpenApi` |
| NSwag | генератор клиентов/кода — избыточен для задачи «читать и пробовать API» |
| Только `/openapi/v1.json` | не закрывает потребность в интерактивной документации для интеграторов |

## Последствия

(+) Один источник правды — OpenAPI-документ; UI не дублирует контракты.
(+) MIT без лицензионных ограничений для enterprise on-prem (§15).
(+) Тест `Scalar_ui_is_served_and_references_openapi_document` фиксирует доступность UI.
(−) Ещё одна зависимость в Gateway; обновляется вместе с servicing-линией .NET 10.
UI публикуется без авторизации, как и сам OpenAPI-документ (dev-контур co-host);
при выделении Gateway за YARP доступ к `/scalar` ограничивается политикой окружения.
