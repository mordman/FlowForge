using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M3.2 — Vector/Agent на fake-HTTP.</summary>
public sealed class VectorAgentBlocksTests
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
                    request.RequestUri?.ToString() ?? "", body, null);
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
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => Task.FromResult(new ResolvedCredential(
                reference, "httpBearer", new Dictionary<string, string> { ["apiKey"] = "k" }));
    }

    private static BlockContext Ctx(
        JsonObject config, IReadOnlyList<Item>? items, IHttpClientFactory http,
        IVectorStore? vectors = null)
        => TestBlocks.Ctx(config, items, credentials: new MemoryCredentials(),
            http: http, vectors: vectors);

    private static string ChatResponse(string content) => JsonNode.Parse($$"""
        { "choices": [ { "message": { "role": "assistant", "content": {{JsonSerializer.Serialize(content)}} } } ],
          "usage": { "prompt_tokens": 5, "completion_tokens": 7 } }
        """)!.AsObject().ToJsonString();

    [Fact]
    public async Task InMemoryVectorStore_upserts_and_ranks_by_cosine()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync("kb", [
            new VectorRecord("a", [1, 0, 0], new JsonObject { ["title"] = "Плата" }),
            new VectorRecord("b", [0, 1, 0], new JsonObject { ["title"] = "Отпуск" }),
            new VectorRecord("a", [1, 1, 0], new JsonObject { ["title"] = "Плата v2" }),  // upsert по id
        ]);

        var matches = await store.SearchAsync("kb", [1, 0.9, 0], topK: 2);

        Assert.Equal(2, matches.Count);
        Assert.Equal("a", matches[0].Id);                          // тот же вектор
        Assert.Equal("Плата v2", (string?)matches[0].Metadata["title"]);   // обновлённая запись
        Assert.True(matches[0].Score > matches[1].Score);
        Assert.Empty(await store.SearchAsync("нет-такой", [1, 0, 0]));
    }

    [Fact]
    public async Task VectorUpsert_embeds_items_and_stores_metadata()
    {
        var store = new InMemoryVectorStore();
        var http = new FakeHttp(_ => (JsonNode.Parse("""
            { "data": [ { "index": 0, "embedding": [1, 0] }, { "index": 1, "embedding": [0, 1] } ] }
            """)!.AsObject().ToJsonString(), "application/json"));

        var result = await new VectorUpsertBlock().ExecuteAsync(
            Ctx(new JsonObject
            {
                ["collection"] = "kb",
                ["model"] = "text-embedding-3-small",
                ["credential"] = "cred://llm",
            }, TestBlocks.Items(
                """{ "id": "doc-1", "title": "Тарифы" }""",
                """{ "id": "doc-2", "title": "Отпуска" }"""),
                http, store),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal(2, (int?)item["upserted"]!);
        Assert.Equal(2, (int?)item["dimensions"]!);
        var all = await store.SearchAsync("kb", [0.9, 0.1], topK: 5);
        Assert.Equal(2, all.Count);                                   // обе записи релевантны
        Assert.Equal("doc-1", all[0].Id);
        Assert.Equal("Тарифы", (string?)all[0].Metadata["title"]);   // метаданные = item
    }

    [Fact]
    public async Task VectorSearch_returns_top_k_matches()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync("kb", [
            new VectorRecord("тарифы", [1, 0], new JsonObject()),
            new VectorRecord("отпуска", [0, 1], new JsonObject()),
        ]);
        var http = new FakeHttp(_ => (JsonNode.Parse("""
            { "data": [ { "index": 0, "embedding": [0.9, 0.1] } ] }
            """)!.AsObject().ToJsonString(), "application/json"));

        var result = await new VectorSearchBlock().ExecuteAsync(
            Ctx(new JsonObject
            {
                ["collection"] = "kb",
                ["model"] = "text-embedding-3-small",
                ["credential"] = "cred://llm",
                ["query"] = "сколько стоит тариф",
                ["topK"] = 1,
            }, [], http, store),
            CancellationToken.None);

        var match = Assert.Single(result.Ports["main"]);
        Assert.Equal("тарифы", (string?)match.Json["id"]!);
        Assert.True((double)match.Json["score"]! > 0.9);
    }

    [Fact]
    public async Task RagQuery_answers_with_sources()
    {
        var store = new InMemoryVectorStore();
        await store.UpsertAsync("kb", [
            new VectorRecord("doc-9", [1, 0], new JsonObject { ["text"] = "Тариф Pro: 990 ₽/мес" }),
        ]);
        var http = new FakeHttp(request =>
        {
            var body = JsonNode.Parse(request.Body)!.AsObject();
            if (body["input"] is not null)                          // /embeddings
                return (JsonNode.Parse("""
                    { "data": [ { "index": 0, "embedding": [1, 0] } ] }
                    """)!.AsObject().ToJsonString(), "application/json");
            return (ChatResponse("Тариф Pro стоит 990 ₽/мес [doc-9]."), "application/json");
        });

        var result = await new RagQueryBlock().ExecuteAsync(
            Ctx(new JsonObject
            {
                ["collection"] = "kb",
                ["model"] = "gpt-4o-mini",
                ["embedModel"] = "text-embedding-3-small",
                ["credential"] = "cred://llm",
                ["question"] = "сколько стоит Pro?",
            }, [], http, store),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("Тариф Pro стоит 990 ₽/мес [doc-9].", (string?)item["answer"]!);
        var source = Assert.Single(item["sources"]!.AsArray());
        Assert.Equal("doc-9", (string?)source!["id"]!);
        var userMessage = JsonNode.Parse(http.Requests.Single(r =>
            r.Url.EndsWith("/chat/completions")).Body)!["messages"]!.AsArray()[1]!["content"]!.ToString();
        Assert.Contains("doc-9", userMessage);                       // контекст с источниками
    }

    [Fact]
    public async Task AgentLoop_calls_tool_then_finishes()
    {
        var toolCalls = new List<string>();
        var http = new FakeHttp(request =>
        {
            if (request.Url.EndsWith("/chat/completions"))
            {
                var body = JsonNode.Parse(request.Body)!.AsObject();
                var messageCount = body["messages"]!.AsArray().Count;
                return messageCount == 2                              // первый шаг
                    ? (ChatResponse("""{ "tool": "weather", "arguments": { "city": "Москва" } }"""),
                       "application/json")
                    : (ChatResponse("""{ "final": "В Москве +18 °C" }"""), "application/json");
            }
            toolCalls.Add($"{request.Url}:{request.Body}");
            return ("""{ "temperature": 18.5 }""", "application/json");
        });

        var result = await new AgentLoopBlock().ExecuteAsync(
            Ctx(new JsonObject
            {
                ["model"] = "gpt-4o-mini",
                ["credential"] = "cred://llm",
                ["goal"] = "Какая погода в Москве?",
                ["tools"] = JsonNode.Parse("""
                    [ { "name": "weather", "description": "Погода в городе", "url": "http://tools/weather" } ]
                    """)!.AsArray(),
                ["maxSteps"] = 3,
            }, [], http),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("В Москве +18 °C", (string?)item["answer"]!);
        var step = Assert.Single(item["steps"]!.AsArray());
        Assert.Equal("weather", (string?)step!["tool"]!);
        var toolCall = Assert.Single(toolCalls);
        Assert.StartsWith("http://tools/weather:", toolCall);
        var toolArguments = JsonNode.Parse(
            toolCall["http://tools/weather:".Length..])!.AsObject(); // аргументы модели в POST
        Assert.Equal("Москва", (string?)toolArguments["city"]);

        var chatRequests = http.Requests.Where(r => r.Url.EndsWith("/chat/completions")).ToList();
        Assert.Equal(2, chatRequests.Count);                          // шаг с tool + шаг с final
        var secondTurns = JsonNode.Parse(chatRequests[1].Body)!["messages"]!.AsArray();
        Assert.Equal(4, secondTurns.Count);                           // system+goal+assistant+результат
    }

    [Fact]
    public async Task AgentLoop_enforces_max_steps_and_rejects_garbage()
    {
        var loop = new JsonObject
        {
            ["model"] = "m", ["credential"] = "cred://llm", ["goal"] = "делай",
            ["tools"] = JsonNode.Parse("""[ { "name": "t", "description": "d", "url": "http://t" } ]""")!.AsArray(),
            ["maxSteps"] = 1,
        };
        var noFinal = new AgentLoopBlock();
        await Assert.ThrowsAsync<InvalidOperationException>(() => noFinal.ExecuteAsync(
            Ctx(loop, [], new FakeHttp(_ =>
                (ChatResponse("""{ "tool": "t", "arguments": {} }"""), "application/json"))),
            CancellationToken.None));                                 // не уложился в 1 шаг

        var garbage = loop.DeepClone().AsObject();
        garbage["maxSteps"] = 3;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AgentLoopBlock().ExecuteAsync(
                Ctx(garbage, [], new FakeHttp(_ => (ChatResponse("не JSON"), "application/json"))),
                CancellationToken.None));
        Assert.Contains("не JSON", ex.Message);                        // модель обязана вернуть JSON
    }

    [Fact]
    public async Task McpToolCall_performs_jsonrpc_handshake_and_call()
    {
        var http = new FakeHttp(request =>
        {
            var body = JsonNode.Parse(request.Body)!.AsObject();
            if (body["method"]!.ToString() == "initialize")
                return ("""
                    { "jsonrpc": "2.0", "id": 1, "result": { "protocolVersion": "2025-06-18", "capabilities": {} } }
                    """, "application/json");
            return ($$"""
                { "jsonrpc": "2.0", "id": 2, "result": { "content": [ { "type": "text", "text": "Результат инструмента" } ], "isError": false } }
                """, "application/json");
        });

        var result = await new McpToolCallBlock().ExecuteAsync(
            Ctx(new JsonObject
            {
                ["endpoint"] = "http://mcp:8080/rpc",
                ["tool"] = "search_docs",
                ["arguments"] = new JsonObject { ["query"] = "тарифы" },
            }, [], http),
            CancellationToken.None);

        var item = Assert.Single(result.Ports["main"]).Json;
        Assert.Equal("Результат инструмента", (string?)item["text"]!);
        Assert.False((bool?)item["isError"]!);
        Assert.Equal(2, http.Requests.Count);

        var init = JsonNode.Parse(http.Requests[0].Body)!.AsObject();
        Assert.Equal("2.0", (string?)init["jsonrpc"]!);
        Assert.Equal("initialize", (string?)init["method"]!);
        var call = JsonNode.Parse(http.Requests[1].Body)!.AsObject();
        Assert.Equal("tools/call", (string?)call["method"]!);
        Assert.Equal("search_docs", (string?)call["params"]!["name"]!);
        Assert.Equal("тарифы", (string?)call["params"]!["arguments"]!["query"]!);
    }

    [Fact]
    public async Task McpToolCall_surfaces_rpc_error()
    {
        var http = new FakeHttp(_ => ("""
            { "jsonrpc": "2.0", "id": 1, "error": { "code": -32000, "message": "tool not found" } }
            """, "application/json"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new McpToolCallBlock().ExecuteAsync(
                Ctx(new JsonObject
                {
                    ["endpoint"] = "http://mcp/rpc",
                    ["tool"] = "nope",
                }, [], http),
                CancellationToken.None));
        Assert.Contains("tool not found", ex.Message);
    }
}
