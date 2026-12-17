using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M3.4b — ChatMemory vector: AI-эмбеддинги (креда → /embeddings батчем)
/// и локальный hashed-fallback без креды.</summary>
public sealed class ChatMemoryAiTests
{
    private sealed record CapturedRequest(string Url, string Body);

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
                var captured = new CapturedRequest(request.RequestUri?.ToString() ?? "", body);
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

    private sealed record SeededStore(InMemoryChatSessions Store, ChatSession Session);

    private static async Task<SeededStore> SeedSessionAsync()
    {
        var store = new InMemoryChatSessions();
        var session = await store.CreateSessionAsync("wf", "chat", null);
        await store.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "user", "сколько стоит Pro?"));
        await store.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "assistant", "Pro: 990 ₽/мес"));
        await store.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "user", "какая погода?"));
        return new(store, session);
    }

    [Fact]
    public async Task Vector_mode_embeds_query_and_history_in_one_batch()
    {
        var seeded = await SeedSessionAsync();
        JsonObject? capturedPayload = null;
        var http = new FakeHttp(_ =>
        {
            capturedPayload = JsonNode.Parse(_.Body)!.AsObject();
            // query первым + 3 сообщения истории; релевантен первому
            return (JsonNode.Parse("""
                { "data": [
                    { "index": 0, "embedding": [1, 0] },
                    { "index": 1, "embedding": [0.9, 0.1] },
                    { "index": 2, "embedding": [0.2, 0.8] },
                    { "index": 3, "embedding": [0, 1] } ] }
                """)!.AsObject().ToJsonString(), "application/json");
        });

        var block = new ChatMemoryBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["sessionId"] = seeded.Session.SessionId,
            ["mode"] = "vector",
            ["query"] = "тариф",
            ["credential"] = "cred://llm",
            ["model"] = "text-embedding-3-small",
        }, TestBlocks.Items($$"""{ "sessionId": "{{seeded.Session.SessionId}}" }"""),
           credentials: new MemoryCredentials(), http: http, chats: seeded.Store),
           CancellationToken.None);

        // один батч: query + все тексты истории
        var inputs = capturedPayload!["input"]!.AsArray();
        Assert.Equal(4, inputs.Count);
        Assert.Equal("тариф", inputs[0]!.ToString());
        Assert.Equal("сколько стоит Pro?", inputs[1]!.ToString());
        Assert.Equal("какая погода?", inputs[3]!.ToString());

        var items = result.Ports["main"];
        Assert.Equal(2, items.Count);                              // «погода» [0,1] ортогональна → 0
        Assert.Equal("сколько стоит Pro?", (string?)items[0].Json["text"]!);   // косинус выше
        Assert.Equal("Pro: 990 ₽/мес", (string?)items[1].Json["text"]!);
        Assert.True((double)items[0].Json["score"]! > (double)items[1].Json["score"]!);
    }

    [Fact]
    public async Task Vector_mode_without_credential_uses_hashed_fallback()
    {
        var seeded = await SeedSessionAsync();
        var http = new FakeHttp(_ => ("{}", "application/json"));

        var block = new ChatMemoryBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["sessionId"] = seeded.Session.SessionId,
            ["mode"] = "vector",
            ["query"] = "сколько стоит Pro?",
        }, TestBlocks.Items($$"""{ "sessionId": "{{seeded.Session.SessionId}}" }"""),
           http: http, chats: seeded.Store), CancellationToken.None);

        Assert.Empty(http.Requests);                              // без креды — LLM не зовётся
        Assert.Equal(2, result.Ports["main"].Count);               // «погода» нерелевантна
        var item = result.Ports["main"][0];
        Assert.Equal("сколько стоит Pro?", (string?)item.Json["text"]!);   // точное совпадение — top-1
        Assert.True((double)item.Json["score"]! > 0.5);           // локальные эмбеддинги
    }
}
