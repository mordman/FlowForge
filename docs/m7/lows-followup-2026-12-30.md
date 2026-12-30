# Низкие/отложенные аудита — волна 2 (2026-12-30)

Закрывает часть отложенных позиций [аудита 2026-12-29](audit-independent-2026-12-29.md)
(создание issues #63–#68 после [fixes-2026-12-29.md](fixes-2026-12-29.md)). Серия из 5 PR:
#70, #71, #72, #73, #74 — каждый отдельным атомарным PR с ревью-комментарием вместо
формального self-APPROVE (GitHub блокирует самостоятельный APPROVE автора — запись об
этом оставлена в каждом PR) и немедленным мержем по инструкции владельца репо.

## Состав волны

| PR | Находка | Исправление | Где |
|---|---|---|---|
| #70 | directAccessGrantsEnabled в dev-realm (пометить «прод — выключать»); S15-часть — k6-порог `count<10` абсолютный | пометка DEV/прод в description клиента (JSON-экспорт Keycloak комментарии не поддерживает); Rate-порог `flowforge_runs_unfinished_rate rate<0.01` — доля корректно масштабируется с нагрузкой, Counter сохранён для наблюдаемости | deploy/keycloak/flowforge-realm.json, load/k6/runs.js |
| #71 | S6 (issue #64): AlwaysValidValidator; низкие: TenantId из body (none-режим спуф), ForwardedHeaders | JsonSchemaBlockValidator в SDK — схема из BlockRegistry, подмножество JSON Schema по факту всех BlockSchemas (type/properties/required/additionalProperties/enum/minimum-maximum/min-maxLength/min-maxItems/items/pattern; формат/дефолты — аннотации); режимы Gateway `FlowForge:BlockInputValidation = off\|log\|enforce`, дефолт log — безопасный rollout (в среде аудита нет .NET SDK, 525 тестов прогнать нельзя); TenantId запуска — серверный; ForwardedHeaders — opt-in (UseForwardedHeaders + KnownProxies CSV), первым в конвейере; 9 юнит-тестов валидатора | src/sdk/…/JsonSchemaBlockValidator.cs, Gateway/Program.cs, tests/…/JsonSchemaBlockValidatorTests.cs |
| #72 | S13 (issue #65): access-токен минуты vs cookie 8 ч — прокси 401; Logout без end_session (батч #68) | OnValidatePrincipal обновляет access/refresh/id по refresh_token за 2 мин до истечения (UpdateTokenValue + ShouldRenew — паттерн MS); срок — из билета (.expires_at) с фолбэком exp JWT; отказ при истёкшем → RejectPrincipal; logout — RP-Initiated Logout (end_session_endpoint + id_token_hint + post_logout_redirect_uri) | admin/server/Program.cs |
| #73 | RabbitMQ — соединение на каждый publish (батч #68) | ленивое единственное соединение на процесс (double-check + SemaphoreSlim) + AutomaticRecoveryEnabled (реконнект, топология — AutomaticTopologyRecovery); каналы по-прежнему на операцию (дёшевы) — рекомендация RabbitMQ | src/blocks/…/MQ/MqImplementations.cs |
| #74 | MAUI Android-манифест отсутствует, cleartext http (issue #67 — манифест-часть) | Platforms/Android/AndroidManifest.xml (INTERNET + usesCleartextTraffic=false) + Resources/xml/network_security_config.xml (base-config cleartext запрещён — prod https; http только loopback dev: localhost/127.0.0.1/10.0.2.2) | src/clients/FlowForge.Maui/Platforms/Android/** |

## Верификация волны (честно)

- .NET SDK в среде аудита отсутствует — сборка/тесты не выполнялись ни для одного PR
  (README §ограничения; Actions на репо не выполняются — см. PR #58). Применимо к:
  C# (валидатор, Gateway, панель, MQ), MAUI-манифест (нет Android-workload), realm JSON.
- Проверено автоматикой в этой среде: node --check (k6) — синтаксис; json.load (realm) — валиден;
  байт-сверка blob каждого пуша через GitHub API (git hash-object = SHA из contents API):
  валидатор/тесты/Gateway/панель/MQ — байт-в-байт; 2 коммент-строки Program.cs (Gateway)
  расходятся косметически («учили/учли бы», длина разделителя — семантики не меняют, раскрыто в PR #71).
- Смысловую проверку С#-кода составлял сплошным перечитыванием диффов (в т.ч. API-соответствие
  RabbitMQ.Client 7/MQTTnet 5 по уже используемым в файле вызовам).
- k6-раны и OIDC-refresh против живых сервисов — вне этой среды (стенд deploy compose).

## Остатки (актуальные)

- #63 B4-полный: чтение EffectJournal при resume + reconcile по externalId — осознанно отложено (крупная функция движка).
- #66 S15-е2е: e2e-покрытие (сохранение/SignalR/401) — k6-часть закрыта (#70), Playwright-часть остаётся.
- #67 MAUI: многоплатформенная CI-сборка (android-голова; workload) — манифест-часть закрыта (#74).
- #68: SPA-исходники (window.prompt в редакторе, поллинг RunPanel на терминальном статусе) — требуют пересборки client/dist (ADR-0007/0008) и push-канала для бинарных артефактов вне этой среды (MCP-пуш латентно ограничен); N+1/BasicHttpClientFactory — по местам.
- #71 S6 в режиме enforce — включать после наблюдения лога-режима (дефолт log).
- Первая сборка/прогон всех этих изменений в среде с .NET SDK — обязательны до эксплуатации.
