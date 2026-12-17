using System.Text;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>Общий HTTP-слой LLM-блоков (M3.1): OpenAI-совместимый API
/// (/chat/completions, /embeddings), Bearer из креды (apiUrl + apiKey);
/// apiUrl в креде перекрывает дефолт — любой совместимый провайдер.</summary>
internal static class LlmHttp
{
    public const string DefaultApiUrl = "https://api.openai.com/v1";

    public sealed record ChatTurn(string Role, string Content);

    public static async Task<(string Text, JsonObject Usage)> PostChatAsync(
        BlockContext ctx, string blockName,
        IReadOnlyList<ChatTurn> messages, string model,
        double? temperature, int? maxTokens, JsonObject? responseFormat,
        CancellationToken ct)
    {
        var (apiUrl, apiKey) = await ResolveCredentialAsync(ctx, blockName, ct);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray([.. messages.Select(m => new JsonObject
            {
                ["role"] = m.Role, ["content"] = m.Content,
            })]),
        };
        if (temperature is { } temp)
            payload["temperature"] = temp;
        if (maxTokens is { } tokens)
            payload["max_tokens"] = tokens;
        if (responseFormat is not null)
            payload["response_format"] = responseFormat.DeepClone();

        var json = await PostAsync(ctx, blockName, $"{apiUrl}/chat/completions", apiKey, payload, ct);
        var choice = json["choices"]?.AsArray().FirstOrDefault()?["message"]?.AsObject()
            ?? throw new InvalidOperationException($"{blockName}: в ответе нет choices[0].message");
        var content = choice["content"]?.ToString()
            ?? throw new InvalidOperationException($"{blockName}: в ответе нет content");
        return (content, json["usage"]?.AsObject() ?? []);
    }

    public static async Task<IReadOnlyList<double[]>> PostEmbeddingsAsync(
        BlockContext ctx, string blockName, string model,
        IReadOnlyList<string> inputs, CancellationToken ct)
    {
        var (apiUrl, apiKey) = await ResolveCredentialAsync(ctx, blockName, ct);
        var payload = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonArray([.. inputs]),
        };
        var json = await PostAsync(ctx, blockName, $"{apiUrl}/embeddings", apiKey, payload, ct);
        var data = json["data"]?.AsArray()
            ?? throw new InvalidOperationException($"{blockName}: в ответе нет data");
        var vectors = new List<double[]>();
        foreach (var entry in data.OrderBy(d => (int?)d!["index"] ?? 0))
        {
            var embedding = entry["embedding"]?.AsArray()
                ?? throw new InvalidOperationException($"{blockName}: в data нет embedding");
            var vector = new double[embedding.Count];
            for (var i = 0; i < embedding.Count; i++)
                vector[i] = (double)embedding[i]!;
            vectors.Add(vector);
        }
        return vectors;
    }

    public static async Task<(string ApiUrl, string ApiKey)> ResolveCredentialAsync(
        BlockContext ctx, string blockName, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException($"{blockName}: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var apiKey = credential["apiKey"]
            ?? throw new InvalidOperationException($"{blockName}: в креде нет apiKey");
        var apiUrl = (credential["apiUrl"] is { Length: > 0 } url ? url.TrimEnd('/') : DefaultApiUrl);
        return (apiUrl, apiKey);
    }

    private static async Task<JsonObject> PostAsync(
        BlockContext ctx, string blockName, string url, string apiKey,
        JsonObject payload, CancellationToken ct)
    {
        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"{blockName}: HTTP {(int)response.StatusCode}: {Truncate(body)}");
        return JsonNode.Parse(body)?.AsObject()
            ?? throw new InvalidOperationException($"{blockName}: ответ не является JSON-объектом");
    }

    public static string Truncate(string s) => s.Length <= 200 ? s : s[..200] + "…";

    public static string TrimCodeFence(string text)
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

    public static bool TryParseJson(string text, out JsonObject? json)
    {
        try
        {
            json = JsonNode.Parse(text)?.AsObject();
            return json is not null;
        }
        catch (System.Text.Json.JsonException)
        {
            json = null;
            return false;
        }
    }

}
