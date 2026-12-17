using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M3.1 — LLM-ядро на fake-HTTP (OpenAI-совместимые ответы).</summary>
public sealed class LlmCoreBlocksTests
{
    private sealed record CapturedRequest(string Url, string Body, string? Auth);

    private sealed class FakeHttp : IHttpClientFactory
    {
        private readonly Func<CapturedRequest, (string Body, string ContentType)> _respond;
        public readonly List<CapturedRequest> Requests = [];

        public FakeHttp(Func<CapturedRequest, (string, string)> respond) => _respond = respond;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? ""
                    : await request.Content.ReadAsStringAsync(ct);
                var captured = new CapturedRequest(
                    request.RequestUri?.ToString() ?? "",
                    body,
                    request.Headers.Authorization?.ToString());
                owner.Requests.Add(captured);
                var (responseBody, contentType) = owner._respond(captured);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, contentType),
                };
            }
        }
    }

    private sealed class MemoryCredentials : ICredentialResolver
    {
        private readonly string _reference;
        private readonly IReadOnlyDictionary<string, string> _fields;

        public MemoryCredentials(string reference, IReadOnlyDictionary<string, string> fields)
            => (_reference, _fields) = (reference, fields);

        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => Task.FromResult(_reference == reference
                ? new ResolvedCredential(reference, "httpBearer", _fields)
                : throw new KeyNotFoundException($"креда {reference} не найдена"));
    }

    private static BlockContext Ctx(
        JsonObject config, IReadOnlyList<Item>? items,
        ICredentialResolver credentials, IHttpClientFactory http)
        => TestBlocks.Ctx(config, items, credentials: credentials, http: http);

    private static JsonObject ChatResponse(string content) => JsonNode.Parse($$"""
        { "choices": [ { "message": { "role": "assistant", "content": {{JsonSerializer.Serialize(content)}} } } ],
          "usage": { "prompt_tokens": 12, "completion_tokens": 34 } }
        """)!.AsObject();

    [Fact]
    public async Task ChatCompletion_sends_bearer_and_messages()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "sk-test" });
        JsonObject? capturedBody = null;
        string? capturedUrl = null, capturedAuth = null;
        var http = new FakeHttp(r =>
        {
            (capturedUrl, capturedAuth, capturedBody) =
                (r.Url, r.Auth, JsonNode.Parse(r.Body)!.AsObject());
            return (ChatResponse("Здравствуйте!").ToJsonString(), "application/json");
        });

        var block = new ChatCompletionBlock();
        var result = await block.ExecuteAsync(
            Ctx(new JsonObject
            {
                ["model"] = "gpt-4o-mini",
                ["credential"] = "cred://llm",
                ["system"] = "Ты — вежливый ассистент",
                ["prompt"] = "привет",
                ["temperature"] = 0.2,
                ["maxTokens"] = 256,
            }, [], credentials, http),
            CancellationToken.None);

        Assert.EndsWith("/chat/completions", capturedUrl);
        Assert.Equal("Bearer sk-test", capturedAuth);
        Assert.Equal("gpt-4o-mini", (string?)capturedBody!["model"]);
        Assert.Equal(0.2, (double?)capturedBody["temperature"]);
        Assert.Equal(256, (int?)capturedBody["max_tokens"]);
        var messages = capturedBody["messages"]!.AsArray();
        Assert.Equal(2, messages.Count);
        Assert.Equal("system", (string?)messages[0]!["role"]);
        Assert.Equal("Ты — вежливый ассистент", (string?)messages[0]!["content"]);
        Assert.Equal("user", (string?)messages[1]!["role"]);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("Здравствуйте!", (string?)item["text"]);
        Assert.Equal(12, (int?)item["promptTokens"]);
        Assert.Equal(34, (int?)item["completionTokens"]);
    }

    [Fact]
    public async Task ChatCompletion_without_prompt_uses_input_item_json()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "k", ["apiUrl"] = "http://local:1234/v1" });
        string? userContent = null;
        string? capturedUrl = null;
        var http = new FakeHttp(r =>
        {
            capturedUrl = r.Url;
            userContent = JsonNode.Parse(r.Body)!["messages"]!.AsArray()[0]!["content"]!.ToString();
            return (ChatResponse("ок").ToJsonString(), "application/json");
        });

        var block = new ChatCompletionBlock();
        var input = TestBlocks.Item(new JsonObject { ["question"] = "как дела?" });
        await block.ExecuteAsync(
            Ctx(new JsonObject { ["model"] = "qwen", ["credential"] = "cred://llm" },
                [input], credentials, http),
            CancellationToken.None);

        Assert.EndsWith("/v1/chat/completions", capturedUrl);      // apiUrl из креды
        Assert.Contains("question", userContent);                    // JSON входа как промпт
    }

    [Fact]
    public async Task StructuredOutput_parses_json_and_reports_schema()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "k" });
        JsonObject? capturedBody = null;
        var http = new FakeHttp(_ =>
        {
            capturedBody = JsonNode.Parse(_.Body)!.AsObject();
            return (ChatResponse("""{ "sentiment": "positive", "score": 0.93 }""").ToJsonString(),
                "application/json");
        });

        var block = new StructuredOutputBlock();
        var result = await block.ExecuteAsync(
            Ctx(new JsonObject
            {
                ["model"] = "gpt-4o-mini",
                ["credential"] = "cred://llm",
                ["prompt"] = "Определи тональность: Отличный сервис!",
                ["schema"] = JsonNode.Parse("""
                    { "type": "object", "properties": {
                        "sentiment": { "type": "string" }, "score": { "type": "number" } } }
                    """)!.AsObject(),
            }, [], credentials, http),
            CancellationToken.None);

        var responseFormat = capturedBody!["response_format"]!.AsObject();
        Assert.Equal("json_schema", (string?)responseFormat["type"]);
        Assert.Equal("result", (string?)responseFormat["json_schema"]!["name"]);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("positive", (string?)item["sentiment"]);
        Assert.Equal(0.93, (double?)item["score"]);
        Assert.Equal(34, (int?)item["completionTokens"]);
    }

    [Fact]
    public async Task StructuredOutput_trims_code_fence_and_rejects_garbage()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "k" });

        var fenced = new StructuredOutputBlock();
        var result = await fenced.ExecuteAsync(
            Ctx(new JsonObject
            {
                ["model"] = "m", ["credential"] = "cred://llm", ["prompt"] = "p",
                ["schema"] = new JsonObject { ["type"] = "object" },
            }, [], credentials, new FakeHttp(_ =>
                (ChatResponse("```json\n{ \"ok\": true }\n```").ToJsonString(), "application/json"))),
            CancellationToken.None);
        Assert.True((bool?)Assert.Single(result.Ports["main"]).Json["ok"]);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new StructuredOutputBlock().ExecuteAsync(
                Ctx(new JsonObject
                {
                    ["model"] = "m", ["credential"] = "cred://llm", ["prompt"] = "p",
                    ["schema"] = new JsonObject { ["type"] = "object" },
                }, [], credentials, new FakeHttp(_ =>
                    (ChatResponse("не JSON").ToJsonString(), "application/json"))),
                CancellationToken.None));
    }

    [Fact]
    public void PromptTemplate_renders_per_item_without_llm()
    {
        var block = new PromptTemplateBlock();
        var ctx = TestBlocks.Ctx(
            new JsonObject { ["template"] = "Привет, {{ $json.name }}! Статус: {{ $json.status }}" },
            TestBlocks.Items("""{ "name": "Анна", "status": "ok" }""", """{ "name": "Иван", "status": "new" }"""));

        var result = block.ExecuteAsync(ctx, CancellationToken.None).Result;

        var items = result.Ports["main"];
        Assert.Equal(2, items.Count);                                 // по каждому входу
        Assert.Equal("Привет, Анна! Статус: ok", (string?)items[0].Json["rendered"]);
        Assert.Equal("Привет, Иван! Статус: new", (string?)items[1].Json["rendered"]);
    }

    [Fact]
    public async Task Embeddings_batches_items_and_keeps_order()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "k" });
        var http = new FakeHttp(_ => (JsonNode.Parse("""
            { "data": [
                { "index": 1, "embedding": [0.5, 0.5, 0.7, 0.1] },
                { "index": 0, "embedding": [1, 0, 0, 0] } ] }
            """)!.AsObject().ToJsonString(), "application/json"));

        var block = new EmbeddingsBlock();
        var result = await block.ExecuteAsync(
            Ctx(new JsonObject
            {
                ["model"] = "text-embedding-3-small",
                ["credential"] = "cred://llm",
                ["fromItems"] = true,
            }, TestBlocks.Items("""{ "q": "a" }""", """{ "q": "b" }"""), credentials, http),
            CancellationToken.None);

        var items = result.Ports["main"];
        Assert.Equal(2, items.Count);
        Assert.Equal(0, (int?)items[0].Json["index"]);               // позиция в результате
        Assert.Equal(4, (int?)items[0].Json["dimensions"]);
        Assert.Equal(1.0, (double?)items[0].Json["vector"]!.AsArray()[0]);
    }

    [Fact]
    public async Task LlmHttp_reports_http_errors_descriptively()
    {
        var credentials = new MemoryCredentials("cred://llm",
            new Dictionary<string, string> { ["apiKey"] = "k" });
        var factory = new RateLimitedFactory();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ChatCompletionBlock().ExecuteAsync(
                Ctx(new JsonObject { ["model"] = "m", ["credential"] = "cred://llm", ["prompt"] = "p" },
                    [], credentials, factory),
                CancellationToken.None));
        Assert.Contains("LLM.ChatCompletion", ex.Message);
    }

    /// <summary>Всегда 429 — проверка текста ошибки LlmHttp.</summary>
    private sealed class RateLimitedFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler());

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{ "error": "rate limited" }""",
                        Encoding.UTF8, "application/json"),
                });
        }
    }
}
