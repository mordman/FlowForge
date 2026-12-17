# M3 — AI/LLM-платформа (LLM-01..16, ChatGateway §8, AI-память)

План этапа M3. Рабочий процесс прежний: генераторы в `/home/z/my-project/scripts/gen_m3*.py`
(скрипты — источник правды, правки зеркалить в них), ветка `feature/m3-<срез>`, PR + CI
(build + валидация артефактов) + merge в main. Каждый срез закрывает строки каталога
`registry/block-catalog.json` и обновляет счётчик реестра в
`tests/FlowForge.Blocks.Std.Tests/RegistryAndInnValidatorTests.cs`.

## Срезы

| Срез | Состав | Статус |
|---|---|---|
| **M3.1** | **LLM-ядро (4)**: LLM-01 ChatCompletion (OpenAI-совместимый /chat/completions, Bearer из креды, temperature/maxTokens, system+prompt), LLM-02 StructuredOutput (response_format json_schema, строгий парсинг JSON-ответа), LLM-03 PromptTemplate (локальная интерполяция, без LLM), LLM-04 Embeddings (/embeddings, батч input); общий LlmHttp-хелпер; креда apiUrl+apiKey | ✅ |
| **M3.2** | **Vector/Agent (5)**: LLM-05 VectorUpsert + LLM-06 VectorSearch (порт IVectorStore + in-memory, косинус), LLM-07 RagQuery (VectorSearch → контекст → ChatCompletion с цитатами), LLM-08 AgentLoop (tool-calling: tools = HTTP-endpoints, maxSteps, история шагов в item), LLM-09 McpToolCall (MCP-клиент, JSON-RPC 2.0: initialize → tools/call) | ✅ |
| **M3.3** | **LLM-обёртки (7)**: LLM-10 Summarize, LLM-11 Translate, LLM-12 Classify, LLM-13 ExtractEntities, LLM-14 Moderation (системные промпты поверх ChatCompletion) + LLM-15 SpeechToText (multipart из IBinaryStore → текст), LLM-16 TextToSpeech (ответ → IBinaryStore ref) | ✅ |
| **M3.4** | **ChatGateway-вынос (§8)**: чаты в отдельный сервис на контрактах SDK (IChatSessionStore/IChatNotifier), ArchUnitNET-слои; ChatMemory vector → IAICompletion-эмбеддинги (fallback hashed); Git-синк: remote-пуш? (по §6 — только если есть честный транспорт) | ✅ (кроме remote-пуша — см. M3.5) |
| **M3.5** | Закрытие M3: §18-чек-лист, файл непрерывности | ✅ |

## Решения

- **Провайдер AI**: OpenAI-совместимый HTTP API (apiUrl в креде перекрывает дефолт) —
  работает с OpenAI/vLLM/Ollama-совместимыми/GigaChat-совместимыми эндпоинтами; без
  вендор-локов в коде блоков. Тесты — fake-HTTP (паттерн NetBlocksTests.FakeHttp).
- **Векторная БД**: порт `IVectorStore` в SDK + in-memory реализация (косинус); Qdrant/PGVector —
  реализациями порта в M4, контракт не меняется.
- **AgentLoop tools**: инструмент = HTTP-endpoint (name/description/url) — сценарист может
  указать на любой HTTP-сервис; ответ инструмента возвращается модели на следующем шаге.
- **MCP**: платформа — только MCP-клиент (§4 каталога): JSON-RPC 2.0 поверх HTTP.
- Блоки не ходят в сеть напрямую при Parse; все запросы — в ExecuteAsync через `ctx.Http`.
- **M3.4 (§8)**: чаты — отдельный сервис FlowForge.ChatGateway (сессии, REST /api/v1/chats/*,
  /widget, /hubs/chat, internal-поверхность /internal/sessions/*); Gateway — движок на
  контрактах SDK (HttpChatSessionStore/HttpChatNotifier) + internal-эндпоинты
  (chat-triggers валидация, chat-runs запуск). ChatMemory vector: с config.credential —
  AI-эмбеддинги одним батчем (query+история), без — прежние hashed. Git-remote для синка
  не вошёл (честного транспорта в песочнице нет) — перенесён в M3.5-заметку.

## Итог M3 (закрыт)

- LLM-группа каталога — **16/16** (LLM-01..16, runtime L2); реестр **136** блоков.
- sln **372/372** (9 проектов, +FlowForge.ChatGateway.Tests); CI runs #65–#72 — success.
- Чаты — отдельный сервис **FlowForge.ChatGateway** (§8); движок Gateway — на контрактах SDK.
- ChatMemory vector — AI-эмбеддинги (батч) с hashed-fallback; IVectorStore — контракт для Qdrant/PGVector (M4).
- Git-remote для синка не реализован: честного транспорта в песочнице нет (локальный
  Git-каталог-синк есть с M2.5); кандидаты на M4 при появлении целевого Git-хостинга.
