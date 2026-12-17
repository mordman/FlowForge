namespace FlowForge.Blocks.Std;

using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

/// <summary>LLM-11 Translate: перевод текста на targetLang (sourceLang опционален).</summary>
[Block("LLM.Translate", "1.0.0", Category = "LLM", DisplayName = "Translate")]
public sealed class TranslateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.Translate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "targetLang": { "type": "string", "title": "Целевой язык" },
            "sourceLang": { "type": "string", "title": "Исходный язык (auto)" }
          },
          "required": ["model", "credential", "text", "targetLang"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(
            ctx.Config.Get<string>("text")
                ?? throw new InvalidOperationException("LLM.Translate: config.text обязателен"), ectx);
        var targetLang = Engine.Interpolate(
            ctx.Config.Get<string>("targetLang")
                ?? throw new InvalidOperationException("LLM.Translate: config.targetLang обязателен"), ectx);
        var source = ctx.Config.Get<string>("sourceLang") is { Length: > 0 } sourceLang
            ? $" с {sourceLang}" : "";

        var (translation, usage) = await LlmHttp.PostChatAsync(
            ctx, TypeId,
            [
                new("system",
                    $"Ты — переводчик. Переведи текст{source} на {targetLang}. "
                    + "Верни ТОЛЬКО перевод, без пояснений и кавычек."),
                new("user", text),
            ],
            SummarizeBlock.Model(ctx), null, null, null, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["translation"] = translation,
                ["targetLang"] = targetLang,
                ["completionTokens"] = usage["completion_tokens"]?.GetValue<int>(),
            })],
        });
    }
}

/// <summary>LLM-12 Classify: классификация текста по списку меток; ответ модели
/// обязан быть одной из меток (trim), иначе понятная ошибка.</summary>
[Block("LLM.Classify", "1.0.0", Category = "LLM", DisplayName = "Classify")]
public sealed class ClassifyBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.Classify";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "labels": { "type": "array", "items": { "type": "string" } }
          },
          "required": ["model", "credential", "text", "labels"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var labels = ctx.Config["labels"]?.AsArray()
            ?? throw new InvalidOperationException("LLM.Classify: config.labels обязателен");
        if (labels.Count == 0)
            throw new InvalidOperationException("LLM.Classify: labels пуст");
        var labelList = string.Join(" | ", labels.Select(l => l!.ToString()));
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(
            ctx.Config.Get<string>("text")
                ?? throw new InvalidOperationException("LLM.Classify: config.text обязателен"), ectx);

        var (reply, _) = await LlmHttp.PostChatAsync(
            ctx, TypeId,
            [
                new("system",
                    $"Классифицируй текст. Ответь РОВНО одной меткой из списка, без иных символов: "
                    + labelList),
                new("user", text),
            ],
            SummarizeBlock.Model(ctx), temperature: 0, maxTokens: null, responseFormat: null, ct);

        var label = reply.Trim();
        if (!labels.Any(l => l!.ToString() == label))
            throw new InvalidOperationException(
                $"LLM.Classify: модель вернула метку вне списка ({LlmHttp.Truncate(label)}); список: {labelList}");
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["label"] = label,
                ["labels"] = labels.DeepClone(),
            })],
        });
    }
}

/// <summary>LLM-13 ExtractEntities: извлечение сущностей; модель возвращает
/// JSON-объект сущностей (fields — подсказка, какие сущности нужны).</summary>
[Block("LLM.ExtractEntities", "1.0.0", Category = "LLM", DisplayName = "ExtractEntities")]
public sealed class ExtractEntitiesBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.ExtractEntities";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "fields": { "type": "array", "items": { "type": "string" },
                        "title": "Какие сущности извлечь (подсказка модели)" }
          },
          "required": ["model", "credential", "text", "fields"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fields = ctx.Config["fields"]?.AsArray()
            ?? throw new InvalidOperationException("LLM.ExtractEntities: config.fields обязателен");
        if (fields.Count == 0)
            throw new InvalidOperationException("LLM.ExtractEntities: fields пуст");
        var fieldList = string.Join(", ", fields.Select(f => f!.ToString()));
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(
            ctx.Config.Get<string>("text")
                ?? throw new InvalidOperationException("LLM.ExtractEntities: config.text обязателен"), ectx);

        var (reply, _) = await LlmHttp.PostChatAsync(
            ctx, TypeId,
            [
                new("system",
                    "Извлеки из текста сущности и верни ТОЛЬКО JSON-объект вида "
                    + $"{{ {fieldList} }}. Значения — строки или null, если сущность не найдена."),
                new("user", text),
            ],
            SummarizeBlock.Model(ctx), temperature: 0, maxTokens: null, responseFormat: null, ct);

        if (!LlmHttp.TryParseJson(LlmHttp.TrimCodeFence(reply), out var entities))
            throw new InvalidOperationException(
                $"LLM.ExtractEntities: модель вернула не JSON: {LlmHttp.Truncate(reply)}");
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(entities!.DeepClone().AsObject())],
        });
    }
}

/// <summary>LLM-14 Moderation: проверка контента; модель возвращает JSON
/// {flagged: bool, categories: {…}} по списку категорий config.categories.</summary>
[Block("LLM.Moderation", "1.0.0", Category = "LLM", DisplayName = "Moderation")]
public sealed class ModerationBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.Moderation";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "categories": { "type": "array", "items": { "type": "string" },
                             "default": ["hate", "violence", "sexual", "spam"] }
          },
          "required": ["model", "credential", "text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var categories = ctx.Config["categories"]?.AsArray()
            ?? JsonNode.Parse("""["hate", "violence", "sexual", "spam"]""")!.AsArray();
        var categoryList = string.Join(", ", categories.Select(c => c!.ToString()));
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(
            ctx.Config.Get<string>("text")
                ?? throw new InvalidOperationException("LLM.Moderation: config.text обязателен"), ectx);

        var (reply, _) = await LlmHttp.PostChatAsync(
            ctx, TypeId,
            [
                new("system",
                    "Ты — модератор. Проверь текст на нарушения и верни ТОЛЬКО JSON-объект "
                    + "{ \"flagged\": bool, \"categories\": { «категория\": bool } } "
                    + $"по категориям: {categoryList}."),
                new("user", text),
            ],
            SummarizeBlock.Model(ctx), temperature: 0, maxTokens: null, responseFormat: null, ct);

        if (!LlmHttp.TryParseJson(LlmHttp.TrimCodeFence(reply), out var verdict)
            || verdict!["flagged"] is not JsonValue)
            throw new InvalidOperationException(
                $"LLM.Moderation: модель вернула не JSON {{flagged,categories}}: {LlmHttp.Truncate(reply)}");
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["flagged"] = verdict["flagged"]!.GetValue<bool>(),
                ["categories"] = verdict["categories"]?.DeepClone() ?? new JsonObject(),
            })],
        });
    }
}

/// <summary>LLM-15 SpeechToText: распознавание речи — multipart-загрузка файла
/// из IBinaryStore в /audio/transcriptions (OpenAI-совместимый API).</summary>
[Block("LLM.SpeechToText", "1.0.0", Category = "LLM", DisplayName = "SpeechToText")]
public sealed class SpeechToTextBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.SpeechToText";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "fileRef": { "type": "string", "title": "Аудио в IBinaryStore (выражение)" },
            "language": { "type": "string", "title": "Код языка (опц.)" }
          },
          "required": ["model", "credential", "fileRef"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.SpeechToText: config.model обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var fileRef = Engine.Interpolate(
            ctx.Config.Get<string>("fileRef")
                ?? throw new InvalidOperationException("LLM.SpeechToText: config.fileRef обязателен"),
            ectx);
        var (apiUrl, apiKey) = await LlmHttp.ResolveCredentialAsync(ctx, TypeId, ct);

        await using var audio = await ctx.Binary.GetAsync(fileRef, ct);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(model), "model" },
            { new StreamContent(audio), "file", Path.GetFileName(fileRef) },
        };
        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"{apiUrl}/audio/transcriptions") { Content = form };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"LLM.SpeechToText: HTTP {(int)response.StatusCode}: {LlmHttp.Truncate(body)}");
        var text = JsonNode.Parse(body)?["text"]?.ToString()
            ?? throw new InvalidOperationException(
                $"LLM.SpeechToText: в ответе нет text: {LlmHttp.Truncate(body)}");

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["text"] = text,
                ["fileRef"] = fileRef,
                ["model"] = model,
            })],
        });
    }
}

/// <summary>LLM-16 TextToSpeech: синтез речи — POST /audio/speech, бинарный
/// ответ сохраняется в IBinaryStore; выход — ссылка на аудио.</summary>
[Block("LLM.TextToSpeech", "1.0.0", Category = "LLM", DisplayName = "TextToSpeech")]
public sealed class TextToSpeechBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "LLM.TextToSpeech";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "model": { "type": "string" },
            "credential": { "type": "string" },
            "text": { "type": "string", "title": "Текст (выражение)" },
            "voice": { "type": "string", "default": "alloy" }
          },
          "required": ["model", "credential", "text"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var model = ctx.Config.Get<string>("model")
            ?? throw new InvalidOperationException("LLM.TextToSpeech: config.model обязателен");
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var text = Engine.Interpolate(
            ctx.Config.Get<string>("text")
                ?? throw new InvalidOperationException("LLM.TextToSpeech: config.text обязателен"),
            ectx);
        var voice = ctx.Config.Get<string>("voice") ?? "alloy";
        var (apiUrl, apiKey) = await LlmHttp.ResolveCredentialAsync(ctx, TypeId, ct);

        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{apiUrl}/audio/speech")
        {
            Content = new StringContent(
                new JsonObject { ["model"] = model, ["input"] = text, ["voice"] = voice }
                    .ToJsonString(),
                Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(
                $"LLM.TextToSpeech: HTTP {(int)response.StatusCode}: {LlmHttp.Truncate(error)}");
        }
        await using var audio = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        await audio.CopyToAsync(buffer, ct);          // HTTP-стрим не обязан быть seekable
        buffer.Position = 0;
        var audioRef = await ctx.Binary.PutAsync(
            buffer, $"{ctx.RunId}-tts.mp3", ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["audioRef"] = audioRef,
                ["bytes"] = (int)buffer.Length,
                ["voice"] = voice,
                ["model"] = model,
            })],
        });
    }
}
