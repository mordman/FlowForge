using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>LLM-05 VectorUpsert: векторизовать входные items (или config.text)
/// через /embeddings и записать в IVectorStore; метаданные = item целиком.</summary>
[Block("LLM.VectorUpsert", "1.0.0", Category = "LLM", DisplayName = "VectorUpsert")]
public sealed class VectorUpsertBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.VectorUpsert";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "collection": { "type": "string", "title": "Коллекция" },
            "model": { "type": "string", "title": "Модель эмбеддингов" },
            "credential": { "type": "string", "title": "cred:// (apiKey, опц. apiUrl)" },
            "text": { "type": "string", "title": "Текст (выражение) — иначе JSON каждого item" },
            "idField": { "type": "string", "title": "Поле item для id (default: id)" }
          },
          "required": ["collection", "model", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = ctx.Vectors
            ?? throw new InvalidOperationException(
                "LLM.VectorUpsert: векторное хранилище не настроено (IVectorStore)");
        var collection = ctx.Config.Get<string>("collection")
            ?? throw new InvalidOperationException("LLM.VectorUpsert: config.collection обязателен");
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.VectorUpsert: config.model обязателен");
        var idField = ctx.Config.Get<string>("idField") ?? "id";
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        List<string> inputs;
        List<Item> sources;
        if (ctx.Config.Get<string>("text") is { Length: > 0 } textTemplate)
        {
            inputs = [Engine.Interpolate(textTemplate, ectx)];
            sources = ctx.Input.Items.Count > 0 ? [.. ctx.Input.Items] : [new Item(new JsonObject())];
        }
        else
        {
            sources = [.. ctx.Input.Items];
            if (sources.Count == 0)
                throw new InvalidOperationException(
                    "LLM.VectorUpsert: входной батч пуст (или задайте config.text)");
            inputs = [.. sources.Select(i => i.Json.ToJsonString())];
        }

        var vectors = await LlmHttp.PostEmbeddingsAsync(ctx, TypeId, model, inputs, ct);
        var records = vectors.Select((vector, index) => new VectorRecord(
            sources[index].Json[idField]?.ToString() ?? $"item-{index}",
            vector,
            sources[index].Json.DeepClone().AsObject())).ToList();
        await store.UpsertAsync(collection, records, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["collection"] = collection,
                ["upserted"] = records.Count,
                ["dimensions"] = vectors.FirstOrDefault()?.Length ?? 0,
            })],
        });
    }
}

/// <summary>LLM-06 VectorSearch: query → эмбеддинг → top-K ближайших записей.</summary>
[Block("LLM.VectorSearch", "1.0.0", Category = "LLM", DisplayName = "VectorSearch")]
public sealed class VectorSearchBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.VectorSearch";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "collection": { "type": "string" },
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "query": { "type": "string", "title": "Запрос (выражение)" },
            "topK": { "type": "integer", "default": 5, "minimum": 1 }
          },
          "required": ["collection", "model", "credential", "query"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = ctx.Vectors
            ?? throw new InvalidOperationException(
                "LLM.VectorSearch: векторное хранилище не настроено (IVectorStore)");
        var collection = ctx.Config.Get<string>("collection")
            ?? throw new InvalidOperationException("LLM.VectorSearch: config.collection обязателен");
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.VectorSearch: config.model обязателен");
        var topK = Math.Max(1, ctx.Config.Get<int?>("topK") ?? 5);
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var query = Engine.Interpolate(
            ctx.Config.Get<string>("query")
                ?? throw new InvalidOperationException("LLM.VectorSearch: config.query обязателен"),
            ectx);

        var embeddings = await LlmHttp.PostEmbeddingsAsync(ctx, TypeId, model, [query], ct);
        var matches = await store.SearchAsync(collection, embeddings[0], topK, ct);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. matches.Select(m => new Item(new JsonObject
            {
                ["id"] = m.Id,
                ["score"] = m.Score,
                ["metadata"] = m.Metadata.DeepClone(),
            }))],
        });
    }
}

/// <summary>LLM-07 RagQuery: VectorSearch по вопросу → контекст → ChatCompletion
/// с требованием цитировать источники [id]. Выход: answer + sources.</summary>
[Block("LLM.RagQuery", "1.0.0", Category = "LLM", DisplayName = "RagQuery")]
public sealed class RagQueryBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.RagQuery";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "collection": { "type": "string" },
            "model": { "type": "string", "title": "Модель ответа" },
            "credential": { "type": "string" },
            "question": { "type": "string", "title": "Вопрос (выражение)" },
            "embedModel": { "type": "string", "title": "Модель эмбеддингов (default: model)" },
            "topK": { "type": "integer", "default": 3, "minimum": 1 },
            "system": { "type": "string", "title": "Системный промпт (выражение)" }
          },
          "required": ["collection", "model", "credential", "question"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = ctx.Vectors
            ?? throw new InvalidOperationException(
                "LLM.RagQuery: векторное хранилище не настроено (IVectorStore)");
        var collection = ctx.Config.Get<string>("collection")
            ?? throw new InvalidOperationException("LLM.RagQuery: config.collection обязателен");
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.RagQuery: config.model обязателен");
        var topK = Math.Max(1, ctx.Config.Get<int?>("topK") ?? 3);
        var embedModel = ctx.Config.Get<string>("embedModel") ?? model;
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var question = Engine.Interpolate(
            ctx.Config.Get<string>("question")
                ?? throw new InvalidOperationException("LLM.RagQuery: config.question обязателен"),
            ectx);

        var queryEmbedding = await LlmHttp.PostEmbeddingsAsync(ctx, TypeId, embedModel, [question], ct);
        var matches = await store.SearchAsync(collection, queryEmbedding[0], topK, ct);
        if (matches.Count == 0)
            throw new InvalidOperationException(
                $"LLM.RagQuery: в коллекции {collection} нет релевантных записей");

        var context = new StringBuilder();
        foreach (var match in matches)
            context.AppendLine($"[{match.Id}] {match.Metadata.ToJsonString()}");
        var system = ctx.Config.Get<string>("system") is { Length: > 0 } systemTemplate
            ? Engine.Interpolate(systemTemplate, ectx)
            : "Ты — ассистент. Отвечай ТОЛЬКО по контексту ниже и цитируй источники в квадратных скобках [id].";
        var messages = new List<LlmHttp.ChatTurn>
        {
            new("system", system),
            new("user", $"Контекст:\n{context}\n\nВопрос: {question}"),
        };
        var (answer, usage) = await LlmHttp.PostChatAsync(
            ctx, TypeId, messages, model,
            ctx.Config.Get<double?>("temperature"), ctx.Config.Get<int?>("maxTokens"),
            responseFormat: null, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["question"] = question,
                ["answer"] = answer,
                ["sources"] = new JsonArray([.. matches.Select(m => new JsonObject
                {
                    ["id"] = m.Id, ["score"] = m.Score,
                })]),
                ["completionTokens"] = usage["completion_tokens"]?.GetValue<int>(),
            })],
        });
    }
}

/// <summary>LLM-08 AgentLoop: итерации модели с инструментами (tools = HTTP-endpoints).
/// Модель на каждом шаге возвращает {"tool": name, "arguments": {…}} или {"final": "ответ"}.
/// Вызов инструмента — POST url с телом arguments; результат возвращается модели;
/// лимит maxSteps; история шагов — в выходном item.</summary>
[Block("LLM.AgentLoop", "1.0.0", Category = "LLM", DisplayName = "AgentLoop")]
public sealed class AgentLoopBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.AgentLoop";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "goal": { "type": "string", "title": "Задача (выражение)" },
            "tools": { "type": "array", "title": "Инструменты: [{name, description, url}]",
                       "items": { "type": "object" } },
            "maxSteps": { "type": "integer", "default": 5, "minimum": 1 }
          },
          "required": ["model", "credential", "goal", "tools"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.AgentLoop: config.model обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var goal = Engine.Interpolate(
            ctx.Config.Get<string>("goal")
                ?? throw new InvalidOperationException("LLM.AgentLoop: config.goal обязателен"),
            ectx);
        var tools = ctx.Config["tools"]?.AsArray()
            ?? throw new InvalidOperationException("LLM.AgentLoop: config.tools обязателен");
        var maxSteps = Math.Max(1, ctx.Config.Get<int?>("maxSteps") ?? 5);
        if (tools.Count == 0)
            throw new InvalidOperationException("LLM.AgentLoop: tools пуст");

        var toolManifest = new StringBuilder();
        foreach (var tool in tools.Cast<JsonObject>())
            toolManifest.AppendLine($"- {tool["name"]}: {tool["description"]} ({tool["url"]})");

        var messages = new List<LlmHttp.ChatTurn>
        {
            new("system", string.Join('\n',
                "Ты — агент. Доступные инструменты:",
                toolManifest.ToString(),
                "На каждом шаге отвечай ТОЛЬКО JSON-объектом:",
                "{\"tool\": \"имя\", \"arguments\": {…}} — вызвать инструмент;",
                "{\"final\": \"итоговый ответ\"} — задача решена. Без иных текстов.")),
            new("user", goal),
        };

        var steps = new JsonArray();
        string answer;
        for (var step = 1; ; step++)
        {
            if (step > maxSteps)
                throw new InvalidOperationException(
                    $"LLM.AgentLoop: превышен лимит шагов ({maxSteps}) без final-ответа");
            var (reply, _) = await LlmHttp.PostChatAsync(
                ctx, TypeId, messages, model,
                ctx.Config.Get<double?>("temperature"), maxTokens: null,
                responseFormat: null, ct);

            if (!LlmHttp.TryParseJson(LlmHttp.TrimCodeFence(reply), out var decision))
                throw new InvalidOperationException(
                    $"LLM.AgentLoop: модель вернула не JSON: {LlmHttp.Truncate(reply)}");
            if (decision!["final"]?.ToString() is { } final)
            {
                answer = final;
                break;
            }
            var toolName = decision["tool"]?.ToString()
                ?? throw new InvalidOperationException(
                    $"LLM.AgentLoop: в ответе нет ни tool, ни final: {LlmHttp.Truncate(reply)}");
            var tool = tools.Cast<JsonObject>().FirstOrDefault(t =>
                t["name"]?.ToString() == toolName)
                ?? throw new InvalidOperationException($"LLM.AgentLoop: инструмент {toolName} не объявлен");

            var arguments = decision["arguments"]?.DeepClone().AsObject() ?? [];
            using var client = ctx.Http.CreateClient("blocks");
            using var request = new HttpRequestMessage(HttpMethod.Post, tool["url"]!.ToString())
            {
                Content = new StringContent(arguments.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"LLM.AgentLoop: инструмент {toolName} вернул HTTP {(int)response.StatusCode}: "
                    + LlmHttp.Truncate(body));
            steps.Add(new JsonObject
            {
                ["step"] = step,
                ["tool"] = toolName,
                ["arguments"] = arguments.DeepClone(),
                ["status"] = (int)response.StatusCode,
                ["result"] = LlmHttp.Truncate(body),
            });
            messages.Add(new("assistant", reply));
            messages.Add(new("user", $"Результат инструмента {toolName}:\n{LlmHttp.Truncate(body)}"));
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["answer"] = answer,
                ["steps"] = steps.DeepClone(),
            })],
        });
    }
}

/// <summary>LLM-09 McpToolCall: MCP-клиент (§ каталога: платформа — только клиент).
/// JSON-RPC 2.0 поверх HTTP: initialize → tools/call; Mcp-Session-Id из ответа
/// initialize передаётся в tools/call (streamable HTTP transport).</summary>
[Block("LLM.McpToolCall", "1.0.0", Category = "LLM", DisplayName = "McpToolCall")]
public sealed class McpToolCallBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.McpToolCall";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "endpoint": { "type": "string", "title": "MCP-сервер (URL)" },
            "tool": { "type": "string", "title": "Имя инструмента" },
            "arguments": { "type": "object", "title": "Аргументы (выражения в значениях)" }
          },
          "required": ["endpoint", "tool"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var endpoint = Engine.Interpolate(ctx.Config.Get<string>("endpoint")
            ?? throw new InvalidOperationException("LLM.McpToolCall: config.endpoint обязателен"),
            ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault()));
        var tool = ctx.Config.Get<string>("tool")
            ?? throw new InvalidOperationException("LLM.McpToolCall: config.tool обязателен");
        var arguments = ctx.Config["arguments"]?.DeepClone().AsObject() ?? [];

        using var client = ctx.Http.CreateClient("blocks");

        // 1) initialize (JSON-RPC 2.0)
        var initialize = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "initialize",
            ["params"] = new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "FlowForge", ["version"] = "1.0.0" },
            },
        };
        var (initBody, sessionId) = await PostRpcAsync(client, endpoint, initialize, null, ct);

        // 2) tools/call
        var call = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = tool,
                ["arguments"] = arguments,
            },
        };
        var (callBody, _) = await PostRpcAsync(client, endpoint, call, sessionId, ct);

        var result = callBody["result"]?.AsObject()
            ?? throw new InvalidOperationException(
                "LLM.McpToolCall: в ответе tools/call нет result");
        var content = result["content"]?.AsArray()
            ?? throw new InvalidOperationException(
                "LLM.McpToolCall: в result нет content");
        var text = string.Concat(content.Select(c => c!["text"]?.ToString() ?? ""));

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["tool"] = tool,
                ["text"] = text,
                ["isError"] = result["isError"]?.GetValue<bool>() ?? false,
            })],
        });
    }

    private static async Task<(JsonObject Body, string? SessionId)> PostRpcAsync(
        HttpClient client, string endpoint, JsonObject payload, string? sessionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
            Headers = { Accept = { new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json") } },
        };
        if (sessionId is { Length: > 0 })
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"LLM.McpToolCall: HTTP {(int)response.StatusCode}: {LlmHttp.Truncate(body)}");
        var sessionHeader = response.Headers.TryGetValues("Mcp-Session-Id", out var values)
            ? values.FirstOrDefault() : null;
        var json = JsonNode.Parse(body)?.AsObject()
            ?? throw new InvalidOperationException("LLM.McpToolCall: ответ не является JSON-объектом");
        if (json["error"] is { } rpcError)
            throw new InvalidOperationException(
                $"LLM.McpToolCall: JSON-RPC error: {rpcError.ToJsonString()}");
        return (json, sessionHeader);
    }
}
