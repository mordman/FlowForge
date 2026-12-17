using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M3.4 — HTTP-адаптеры контрактов чатов (Gateway → ChatGateway).</summary>
public sealed class HttpChatStoresTests
{
    private sealed record CapturedRequest(string Url, string Body, string Method);

    private sealed class FakeHttp : System.Net.Http.IHttpClientFactory
    {
        private readonly Func<CapturedRequest, (int Status, string Body)> _respond;
        public readonly List<CapturedRequest> Requests = [];

        public FakeHttp(Func<CapturedRequest, (int, string)> respond) => _respond = respond;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var body = request.Content is null ? ""
                    : await request.Content.ReadAsStringAsync(ct);
                var captured = new CapturedRequest(
                    request.RequestUri?.ToString() ?? "", body, request.Method.Method);
                owner.Requests.Add(captured);
                var (status, responseBody) = owner._respond(captured);
                return new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    private static IConfiguration Config(string url)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FlowForge:ChatGatewayUrl"] = url,
            }).Build();

    private const string SessionJson = """
        { "sessionId": "chat-1", "workflowId": "wf", "nodeId": "chat", "title": "Чат 1",
          "history": [ { "sessionId": "chat-1", "role": "user", "text": "привет",
                         "fileRef": null, "at": "2026-01-01T00:00:00Z" } ],
          "createdAt": "2026-01-01T00:00:00Z", "lastActivityAt": "2026-01-01T00:00:01Z" }
        """;

    [Fact]
    public async Task GetAsync_maps_session_and_null_on_404()
    {
        var http = new FakeHttp(r => r.Url.EndsWith("/internal/sessions/chat-1")
            ? (200, SessionJson)
            : (404, "{}"));
        var store = new HttpChatSessionStore(Config("http://cg:8090"), http);

        var session = await store.GetAsync("chat-1");
        Assert.NotNull(session);
        Assert.Equal("wf", session!.WorkflowId);
        Assert.Single(session.History);
        Assert.Equal("привет", session.History[0].Text);

        Assert.Null(await store.GetAsync("chat-none"));
    }

    [Fact]
    public async Task GetHistoryAsync_maps_messages_and_throws_on_404()
    {
        var http = new FakeHttp(_ => (200, """
            { "sessionId": "chat-1",
              "messages": [ { "sessionId": "chat-1", "role": "assistant", "text": "ответ",
                              "fileRef": null, "at": "2026-01-01T00:00:00Z" } ] }
            """));
        var store = new HttpChatSessionStore(Config("http://cg:8090"), http);

        var history = await store.GetHistoryAsync("chat-1");
        var message = Assert.Single(history);
        Assert.Equal("assistant", message.Role);
        Assert.Equal("ответ", message.Text);

        var http404 = new FakeHttp(_ => (404, "{}"));
        var missing = new HttpChatSessionStore(Config("http://cg:8090"), http404);
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => missing.GetHistoryAsync("chat-none"));
    }

    [Fact]
    public async Task AppendAsync_and_notifier_post_to_chatgateway()
    {
        var http = new FakeHttp(_ => (200, "{ \"delivered\": true }"));
        var config = Config("http://cg:8090");
        var store = new HttpChatSessionStore(config, http);
        var notifier = new HttpChatNotifier(config, http);

        await store.AppendAsync("chat-1",
            new ChatMessage("chat-1", "assistant", "ответ ассистента", "file-9"));
        await notifier.PublishAsync("chat-1",
            new ChatMessage("chat-1", "assistant", "ответ ассистента"));

        Assert.Equal(2, http.Requests.Count);
        var append = http.Requests[0];
        Assert.Equal("POST", append.Method);
        Assert.EndsWith("/internal/sessions/chat-1/messages", append.Url);
        Assert.Equal("assistant", (string?)JsonNode.Parse(append.Body)!["role"]!);
        Assert.Equal("file-9", (string?)JsonNode.Parse(append.Body)!["fileRef"]!);

        var notify = http.Requests[1];
        Assert.EndsWith("/internal/sessions/chat-1/notify", notify.Url);
        Assert.Equal("ответ ассистента", (string?)JsonNode.Parse(notify.Body)!["text"]!);
    }

    [Fact]
    public async Task CreateSessionAsync_posts_and_maps_session()
    {
        var http = new FakeHttp(_ => (200, SessionJson));
        var store = new HttpChatSessionStore(Config("http://cg:8090"), http);

        var session = await store.CreateSessionAsync("wf", "chat", "Чат 1");

        Assert.Equal("chat-1", session.SessionId);
        var request = Assert.Single(http.Requests);
        Assert.EndsWith("/internal/sessions", request.Url);
        Assert.Equal("wf", (string?)JsonNode.Parse(request.Body)!["workflowId"]!);
        Assert.Equal("Чат 1", (string?)JsonNode.Parse(request.Body)!["title"]!);
    }
}
