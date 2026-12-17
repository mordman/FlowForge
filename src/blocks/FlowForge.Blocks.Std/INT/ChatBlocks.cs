using FlowForge.Expressions;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>INT-02 ChatTrigger: чат-сессия виджета (§4.16) — сообщение пользователя
/// (POST /chats/{wf}/{node}/messages) запускает run; триггерный item несёт
/// sessionId/text/role. Блок в run-контексте пропускает payload дальше.</summary>
[Block("INT.ChatTrigger", "1.0.0", Category = "INT", DisplayName = "ChatTrigger (чат-сессия)")]
public sealed class ChatTriggerBlock : IBlock
{
    public string TypeId => "INT.ChatTrigger";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "welcome": { "type": "string", "title": "Приветствие виджета" },
            "placeholder": { "type": "string", "title": "Плейсхолдер поля ввода" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));

        var payload = ctx.Config.Get<string>("welcome") is { Length: > 0 } welcome
            ? new JsonObject { ["welcome"] = welcome }
            : new JsonObject();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(payload)] }));
    }
}

/// <summary>INT-03 ChatMessage: отправить сообщение/файл в чат-сессию (§4.16).
/// Сообщение публикуется подписчикам сессии немедленно — ответы сценария
/// приходят в виджет по мере исполнения (потоковый ответ).</summary>
[Block("INT.ChatMessage", "1.0.0", Category = "INT", DisplayName = "ChatMessage (в чат)")]
public sealed class ChatMessageBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "INT.ChatMessage";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "sessionId": { "type": "string", "title": "Сессия (выражение; иначе поле sessionId входа)" },
            "text": { "type": "string", "title": "Текст сообщения (выражение)" },
            "fileRef": { "type": "string", "title": "Файл (ссылка)" }
          },
          "required": ["text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = ctx.Chat
            ?? throw new InvalidOperationException(
                "INT.ChatMessage: чат-сессии не настроены (IChatSessionStore не зарегистрирован)");

        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(ctx.Config.Get<string>("text")
            ?? throw new InvalidOperationException("INT.ChatMessage: config.text обязателен"), ectx);
        var sessionId = ctx.Config.Get<string>("sessionId") is { Length: > 0 } sessionTemplate
            ? Engine.Interpolate(sessionTemplate, ectx)
            : ctx.Input.Items.FirstOrDefault()?.Json["sessionId"]?.ToString()
              ?? throw new InvalidOperationException(
                  "INT.ChatMessage: нужен config.sessionId или поле sessionId во входном item");

        var message = new ChatMessage(
            sessionId, "assistant", text, ctx.Config.Get<string>("fileRef"));
        await store.AppendAsync(sessionId, message, ct);
        if (ctx.ChatNotifier is { } notifier)
            await notifier.PublishAsync(sessionId, message, ct);

        var receipt = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["text"] = text,
            ["delivered"] = true,
            ["at"] = message.EffectiveAt,
        };
        if (message.FileRef is { } fileRef)
            receipt["fileRef"] = fileRef;
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(receipt)] });
    }
}

/// <summary>INT-04 ChatMemory: память диалога (§4.16). Режимы:
/// buffer — последние N сообщений; summary — транскрипт с бюджетом символов;
/// vector — топ-K релевантных сообщений (локальные hashed-эмбеддинги + косинус).</summary>
[Block("INT.ChatMemory", "1.0.0", Category = "INT", DisplayName = "ChatMemory (память)")]
public sealed class ChatMemoryBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "INT.ChatMemory";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "sessionId": { "type": "string", "title": "Сессия (выражение; иначе поле sessionId входа)" },
            "mode": { "type": "string", "enum": ["buffer", "summary", "vector"], "default": "buffer" },
            "limit": { "type": "integer", "default": 10, "minimum": 1,
                       "title": "buffer: сообщений; summary: символов; vector: top-K" },
            "query": { "type": "string", "title": "vector: запрос (выражение; иначе последнее сообщение)" },
            "credential": { "type": "string", "title": "cred:// для AI-эмбеддингов (иначе локальные)" },
            "model": { "type": "string", "title": "Модель эмбеддингов (с credential)" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var store = ctx.Chat
            ?? throw new InvalidOperationException(
                "INT.ChatMemory: чат-сессии не настроены (IChatSessionStore не зарегистрирован)");

        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var sessionId = ctx.Config.Get<string>("sessionId") is { Length: > 0 } sessionTemplate
            ? Engine.Interpolate(sessionTemplate, ectx)
            : ctx.Input.Items.FirstOrDefault()?.Json["sessionId"]?.ToString()
              ?? throw new InvalidOperationException(
                  "INT.ChatMemory: нужен config.sessionId или поле sessionId во входном item");
        var mode = ctx.Config.Get<string>("mode") ?? "buffer";
        var limit = Math.Max(1, ctx.Config.Get<int?>("limit") ?? 10);

        var history = await store.GetHistoryAsync(sessionId, ct);
        List<JsonObject> items;
        switch (mode)
        {
            case "summary":
            {
                var lines = history
                    .Select(m => $"{m.Role}: {m.Text}")
                    .ToList();
                var transcript = string.Join("\n", lines);
                if (transcript.Length > limit)   // бюджет символов — хвост диалога
                    transcript = "…" + transcript[^limit..];
                items =
                [
                    new JsonObject
                    {
                        ["sessionId"] = sessionId,
                        ["summary"] = transcript,
                        ["messages"] = history.Count,
                    },
                ];
                break;
            }
            case "vector":
            {
                var queryText = ctx.Config.Get<string>("query") is { Length: > 0 } queryTemplate
                    ? Engine.Interpolate(queryTemplate, ectx)
                    : history.LastOrDefault(m => m.Role == "user")?.Text
                      ?? throw new InvalidOperationException(
                          "INT.ChatMemory: для vector нужен config.query или сообщение user в истории");
                Dictionary<ChatMessage, double[]> vectors;
                double[] query;
                if (ctx.Config.Get<string>("credential") is { } credential)
                {
                    // AI-эмбеддинги (M3.4): query + все тексты истории одним батчем
                    var embeddingsModel = ctx.Config.Get<string>("model") ?? "text-embedding-3-small";
                    var inputs = new List<string> { queryText };
                    inputs.AddRange(history.Select(m => m.Text));
                    var all = await LlmHttp.PostEmbeddingsAsync(ctx, TypeId, embeddingsModel, inputs, ct);
                    query = all[0];
                    vectors = [];
                    for (var i = 0; i < history.Count; i++)
                        vectors[history[i]] = all[i + 1];
                }
                else
                {
                    // локальный fallback: hashed-эмбеддинги без внешних вызовов
                    query = ChatTextEmbeddings.Embed(queryText);
                    vectors = history.ToDictionary(
                        m => m, m => ChatTextEmbeddings.Embed(m.Text));
                }
                items = vectors
                    .Select(pair => (Message: pair.Key, Score: ChatTextEmbeddings.Cosine(
                        pair.Value, query)))
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .Take(limit)
                    .Select(x => ToItem(sessionId, x.Message, x.Score))
                    .ToList();
                break;
            }
            default:
                items = history.TakeLast(limit)
                    .Select(m => ToItem(sessionId, m))
                    .ToList();
                break;
        }

        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [.. items.Select(i => new Item(i))] });
    }

    private static JsonObject ToItem(string sessionId, ChatMessage message, double? score = null)
    {
        var item = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["role"] = message.Role,
            ["text"] = message.Text,
            ["at"] = message.EffectiveAt,
        };
        if (message.FileRef is { } fileRef)
            item["fileRef"] = fileRef;
        if (score is { } value)
            item["score"] = Math.Round(value, 4);
        return item;
    }
}
