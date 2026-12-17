using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>LLM-01 ChatCompletion: промпт → ответ, любой OpenAI-совместимый
/// провайдер (apiUrl в креде). prompt — выражение; без prompt — JSON входного item.</summary>
[Block("LLM.ChatCompletion", "1.0.0", Category = "LLM", DisplayName = "ChatCompletion")]
public sealed class ChatCompletionBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.ChatCompletion";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string", "title": "Модель" },
            "credential": { "type": "string", "title": "cred:// (apiKey, опц. apiUrl)" },
            "system": { "type": "string", "title": "Системный промпт (выражение)" },
            "prompt": { "type": "string", "title": "Промпт (выражение; иначе JSON входа)" },
            "temperature": { "type": "number", "minimum": 0, "maximum": 2 },
            "maxTokens": { "type": "integer", "minimum": 1 }
          },
          "required": ["model", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.ChatCompletion: config.model обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var prompt = ctx.Config.Get<string>("prompt") is { Length: > 0 } promptTemplate
            ? Engine.Interpolate(promptTemplate, ectx)
            : ctx.Input.Items.FirstOrDefault()?.Json.ToJsonString()
              ?? throw new InvalidOperationException(
                  "LLM.ChatCompletion: нужен config.prompt или входной item");

        var messages = new List<LlmHttp.ChatTurn>();
        if (ctx.Config.Get<string>("system") is { Length: > 0 } systemTemplate)
            messages.Add(new("system", Engine.Interpolate(systemTemplate, ectx)));
        messages.Add(new("user", prompt));

        var (text, usage) = await LlmHttp.PostChatAsync(
            ctx, TypeId, messages, model,
            ctx.Config.Get<double?>("temperature"), ctx.Config.Get<int?>("maxTokens"),
            responseFormat: null, ct);

        var item = new JsonObject
        {
            ["text"] = text,
            ["model"] = model,
            ["promptTokens"] = usage["prompt_tokens"]?.GetValue<int>(),
            ["completionTokens"] = usage["completion_tokens"]?.GetValue<int>(),
        };
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(item)] });
    }
}

/// <summary>LLM-02 StructuredOutput: ответ строго по JSON-схеме
/// (response_format json_schema); ответ должен быть валидным JSON-объектом.</summary>
[Block("LLM.StructuredOutput", "1.0.0", Category = "LLM", DisplayName = "StructuredOutput")]
public sealed class StructuredOutputBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.StructuredOutput";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string", "title": "cred:// (apiKey, опц. apiUrl)" },
            "system": { "type": "string", "title": "Системный промпт (выражение)" },
            "prompt": { "type": "string", "title": "Промпт (выражение)" },
            "schema": { "type": "object", "title": "JSON-схема ответа" }
          },
          "required": ["model", "credential", "prompt", "schema"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.StructuredOutput: config.model обязателен");
        var schema = ctx.Config["schema"]?.DeepClone().AsObject()
            ?? throw new InvalidOperationException("LLM.StructuredOutput: config.schema обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var prompt = Engine.Interpolate(
            ctx.Config.Get<string>("prompt")
                ?? throw new InvalidOperationException("LLM.StructuredOutput: config.prompt обязателен"),
            ectx);

        var messages = new List<LlmHttp.ChatTurn>();
        if (ctx.Config.Get<string>("system") is { Length: > 0 } systemTemplate)
            messages.Add(new("system", Engine.Interpolate(systemTemplate, ectx)));
        messages.Add(new("user", prompt));

        var responseFormat = new JsonObject
        {
            ["type"] = "json_schema",
            ["json_schema"] = new JsonObject { ["name"] = "result", ["schema"] = schema },
        };
        var (text, usage) = await LlmHttp.PostChatAsync(
            ctx, TypeId, messages, model,
            ctx.Config.Get<double?>("temperature"), ctx.Config.Get<int?>("maxTokens"),
            responseFormat, ct);

        JsonObject parsed;
        try
        {
            parsed = JsonNode.Parse(TrimCodeFence(text))?.AsObject()
                ?? throw new InvalidOperationException(
                    $"LLM.StructuredOutput: ответ не является JSON-объектом: {LlmHttp.Truncate(text)}");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new InvalidOperationException(
                $"LLM.StructuredOutput: ответ не является корректным JSON: {LlmHttp.Truncate(text)}");
        }
        parsed["model"] = model;
        parsed["completionTokens"] = usage["completion_tokens"]?.GetValue<int>();
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(parsed)] });
    }

    private static string TrimCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = trimmed.IndexOf('\n');
            if (firstLineEnd >= 0 && trimmed.EndsWith("```", StringComparison.Ordinal))
                trimmed = trimmed[(firstLineEnd + 1)..^3];
        }
        return trimmed;
    }
}

/// <summary>LLM-03 PromptTemplate: локальный рендер шаблона с выражениями
/// ({{…}} к vars/params/$json) — без LLM; выход — items по каждому входу.</summary>
[Block("LLM.PromptTemplate", "1.0.0", Category = "LLM", DisplayName = "PromptTemplate")]
public sealed class PromptTemplateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.PromptTemplate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "template": { "type": "string", "title": "Шаблон (выражения {{…}})" }
          },
          "required": ["template"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var template = ctx.Config.Get<string>("template")
            ?? throw new InvalidOperationException("LLM.PromptTemplate: config.template обязателен");
        var sources = ctx.Input.Items.Count > 0
            ? ctx.Input.Items
            : [new Item(new JsonObject())];

        var rendered = new List<Item>();
        foreach (var source in sources)
        {
            var ectx = ExpressionBridge.Context(ctx, source);
            rendered.Add(new Item(new JsonObject
            {
                ["rendered"] = Engine.Interpolate(template, ectx),
            }));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = rendered }));
    }
}

/// <summary>LLM-04 Embeddings: векторизация текста (батч: config.input-выражение
/// или сериализация каждого входного item при fromItems=true).</summary>
[Block("LLM.Embeddings", "1.0.0", Category = "LLM", DisplayName = "Embeddings")]
public sealed class EmbeddingsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.Embeddings";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string", "title": "cred:// (apiKey, опц. apiUrl)" },
            "input": { "type": "string", "title": "Текст (выражение)" },
            "fromItems": { "type": "boolean", "title": "Векторизовать JSON каждого входа" }
          },
          "required": ["model", "credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.Embeddings: config.model обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        List<string> inputs;
        if (ctx.Config.Get<bool?>("fromItems") == true)
        {
            inputs = [.. ctx.Input.Items.Select(i => i.Json.ToJsonString())];
            if (inputs.Count == 0)
                throw new InvalidOperationException(
                    "LLM.Embeddings: fromItems=true, но входной батч пуст");
        }
        else
        {
            inputs = [Engine.Interpolate(
                ctx.Config.Get<string>("input")
                    ?? throw new InvalidOperationException(
                        "LLM.Embeddings: нужен config.input или fromItems=true"),
                ectx)];
        }

        var vectors = await LlmHttp.PostEmbeddingsAsync(ctx, TypeId, model, inputs, ct);
        var items = vectors.Select((vector, index) => new Item(new JsonObject
        {
            ["index"] = index,
            ["dimensions"] = vector.Length,
            ["vector"] = new JsonArray([.. vector.Select(v => (JsonNode)Math.Round(v, 6))]),
        })).ToList();
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
