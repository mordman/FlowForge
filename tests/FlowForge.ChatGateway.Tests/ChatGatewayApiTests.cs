using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.ChatGateway.Tests;

/// <summary>M3.4 — сервис чатов ChatGateway (§8): сессии + REST + виджет +
/// internal-поверхность для движка; Gateway-вызовы (валидация триггера, запуск
/// run) — на fake-HTTP.</summary>
public sealed class ChatGatewayApiTests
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

    private static WebApplicationFactory<Program> CreateFactory(FakeHttp gateway)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FlowForge:GatewayUrl", "http://gateway-test");
            b.ConfigureTestServices(services =>
                services.AddSingleton<System.Net.Http.IHttpClientFactory>(gateway));
        });

    private static FakeHttp OkGateway() => new(r =>
        r.Url.Contains("/wf-unknown") || r.Url.Contains("/chat-unknown")
            ? (404, "{ }")
            : r.Url.EndsWith("/chat-triggers/wf-x/nope")
                ? (404, "{ }")
                : r.Url.Contains("/internal/chat-runs")
                    ? (202, """{ "runId": "run-gw-1" }""")
                    : (200, "{ \"ok\": true }"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    [Fact]
    public async Task Session_create_validates_trigger_via_gateway()
    {
        var http = OkGateway();
        using var factory = CreateFactory(http);
        using var client = factory.CreateClient();

        var session = await PostAsync(client, "/api/v1/chats/wf-x/chat", new { });
        var sessionId = (string)session["sessionId"]!;
        Assert.StartsWith("chat-", sessionId);
        Assert.Contains("/widget?workflowId=wf-x", (string)session["widgetUrl"]!);

        Assert.Contains(http.Requests, r =>
            r.Url == "http://gateway-test/internal/chat-triggers/wf-x/chat");   // валидация
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsJsonAsync("/api/v1/chats/wf-x/nope", new { })).StatusCode);
    }

    [Fact]
    public async Task Message_appends_user_and_forwards_run_to_gateway()
    {
        var http = OkGateway();
        using var factory = CreateFactory(http);
        using var client = factory.CreateClient();
        var session = await PostAsync(client, "/api/v1/chats/wf-x/chat", new { });
        var sessionId = (string)session["sessionId"]!;

        var sent = await PostAsync(client, "/api/v1/chats/wf-x/chat/messages",
            new { sessionId, text = "какой у вас тариф?" });
        Assert.Equal("run-gw-1", (string)sent["runId"]!);

        var runCall = http.Requests.Single(r => r.Url.EndsWith("/internal/chat-runs"));
        var body = JsonNode.Parse(runCall.Body)!.AsObject();
        Assert.Equal("wf-x", (string?)body["workflowId"]!);        // проксирование запуска
        Assert.Equal(sessionId, (string?)body["sessionId"]!);
        Assert.Equal("какой у вас тариф?", (string?)body["text"]!);

        var history = JsonNode.Parse(await (
            await client.GetAsync($"/api/v1/chats/{sessionId}/history")).Content.ReadAsStringAsync())!
            .AsObject();
        var user = Assert.Single(history["messages"]!.AsArray());
        Assert.Equal("user", (string?)user!["role"]!);
        Assert.Equal("какой у вас тариф?", (string?)user!["text"]!);
    }

    [Fact]
    public async Task Unknown_session_and_workflow_are_rejected()
    {
        var http = OkGateway();
        using var factory = CreateFactory(http);
        using var client = factory.CreateClient();

        var noChat = await client.PostAsJsonAsync("/api/v1/chats/wf-unknown/chat", new { });
        Assert.Equal(HttpStatusCode.NotFound, noChat.StatusCode);

        var noSession = await client.PostAsJsonAsync("/api/v1/chats/wf-x/chat/messages",
            new { sessionId = "chat-unknown", text = "?" });
        Assert.Equal(HttpStatusCode.NotFound, noSession.StatusCode);

        var noHistory = await client.GetAsync("/api/v1/chats/chat-unknown/history");
        Assert.Equal(HttpStatusCode.NotFound, noHistory.StatusCode);
    }

    [Fact]
    public async Task Internal_sessions_surface_serves_engine_contracts()
    {
        var http = OkGateway();
        using var factory = CreateFactory(http);
        using var client = factory.CreateClient();

        // создание (HttpChatSessionStore.CreateSessionAsync)
        var created = await PostAsync(client, "/internal/sessions",
            new { workflowId = "wf", nodeId = "chat", title = "Т" });
        var sessionId = (string)created["sessionId"]!;

        // append + история (движок шлёт ответы сценарием)
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            $"/internal/sessions/{sessionId}/messages",
            new { role = "assistant", text = "ответ" })).StatusCode);
        var fetched = JsonNode.Parse(await (
            await client.GetAsync($"/internal/sessions/{sessionId}")).Content.ReadAsStringAsync())!
            .AsObject();
        Assert.Equal("wf", (string?)fetched["workflowId"]!);
        Assert.Single(fetched["history"]!.AsArray());

        // notify (HttpChatNotifier) — пуш без append
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(
            $"/internal/sessions/{sessionId}/notify",
            new { role = "assistant", text = "поток" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(
            "/internal/sessions/chat-none/notify",
            new { role = "assistant", text = "?" })).StatusCode);

        var history = JsonNode.Parse(await (
            await client.GetAsync($"/internal/sessions/{sessionId}/history"))
            .Content.ReadAsStringAsync())!.AsObject();
        Assert.Single(history["messages"]!.AsArray());              // notify не добавил запись
    }

    [Fact]
    public async Task Widget_page_is_served_without_external_deps()
    {
        var http = OkGateway();
        using var factory = CreateFactory(http);
        using var client = factory.CreateClient();

        var page = await client.GetStringAsync("/widget?workflowId=wf&nodeId=chat");

        Assert.Contains("FlowForge чат", page);
        Assert.Contains("/api/v1/chats/", page);
        Assert.DoesNotContain("http://cdn", page);
        Assert.DoesNotContain("https://cdn", page);
    }
}
