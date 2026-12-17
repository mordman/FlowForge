using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.GraphEngine;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M3.4 — внутренняя поверхность Gateway (§8): валидация чат-триггеров,
/// запуск run по сообщению (движковый цикл ChatTrigger→ChatMemory→ChatMessage на
/// контрактах IChatSessionStore/IChatNotifier); публичные чат-эндпоинты и виджет
/// переехали в сервис FlowForge.ChatGateway.</summary>
public sealed class InternalChatApiTests
{
    private sealed class CapturingNotifier : IChatNotifier
    {
        public readonly List<string> Pushed = [];
        public Task PublishAsync(string sessionId, ChatMessage message, CancellationToken ct = default)
        {
            lock (Pushed) Pushed.Add($"{sessionId}:{message.Role}:{message.Text}");
            return Task.CompletedTask;
        }
    }

    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-ichat-{Guid.NewGuid():N}.db")}");
            b.ConfigureTestServices(services =>
            {
                // движковый цикл в тесте — на локальных сторах (не HTTP)
                services.AddSingleton<IChatSessionStore, InMemoryChatSessions>();
                services.AddSingleton<IChatNotifier, CapturingNotifier>();
            });
        });

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static JsonObject WorkflowDsl(string id) => JsonNode.Parse($$"""
        { "schemaVersion": "1.0",
          "metadata": { "id": "{{id}}", "name": "Чат-бот", "version": "1.0.0" },
          "graph": { "nodes": [
              { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "chat", "type": "INT.ChatTrigger", "version": "1.0.0",
                "config": { "welcome": "Здравствуйте!" } },
              { "id": "memory", "type": "INT.ChatMemory", "version": "1.0.0",
                "config": { "mode": "buffer", "limit": 5 } },
              { "id": "reply", "type": "INT.ChatMessage", "version": "1.0.0",
                "config": { "text": "Принято: смотрю историю диалога" } } ],
            "edges": [
              { "from": "start", "to": "chat" },
              { "from": "chat", "to": "memory" },
              { "from": "memory", "to": "reply" } ] } }
        """)!.AsObject();

    [Fact]
    public async Task Chat_run_endpoint_starts_engine_loop_and_assistant_replies()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-ichat"));

        var store = factory.Services.GetRequiredService<IChatSessionStore>();
        var session = await store.CreateSessionAsync("wf-ichat", "chat", null);
        var notifier = (CapturingNotifier)factory.Services.GetRequiredService<IChatNotifier>();
        // user-сообщение в историю добавляет ChatGateway (владелец сессий, §8)
        await store.AppendAsync(session.SessionId,
            new ChatMessage(session.SessionId, "user", "какой у вас тариф?"));

        var response = await client.PostAsJsonAsync("/internal/chat-runs", new
        {
            workflowId = "wf-ichat", nodeId = "chat",
            sessionId = session.SessionId, text = "какой у вас тариф?",
        });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["runId"]!.ToString();

        // движок: ChatTrigger → ChatMemory → ChatMessage (append → notify; блок пишет
        // историю раньше notify — поллим ОБА, иначе гонка на нагруженном раннере)
        for (var i = 0; i < 100; i++)
        {
            var history = await store.GetHistoryAsync(session.SessionId);
            string[] pushed;
            lock (notifier.Pushed)
                pushed = [.. notifier.Pushed];
            if (history.Count >= 2 && pushed.Length > 0)
            {
                Assert.Equal("user", history[0].Role);
                Assert.Equal("какой у вас тариф?", history[0].Text);
                Assert.Equal("assistant", history[1].Role);
                Assert.Equal("Принято: смотрю историю диалога", history[1].Text);
                Assert.Contains($"{session.SessionId}:assistant:Принято: смотрю историю диалога", pushed);
                return;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId}: ассистент не ответил (история/notify)");
    }

    [Fact]
    public async Task Chat_triggers_validation_and_unknowns_are_rejected()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-val"));

        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/internal/chat-triggers/wf-val/chat")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/internal/chat-triggers/wf-val/nope")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/internal/chat-triggers/wf-unknown/chat")).StatusCode);

        var unknownWorkflow = await client.PostAsJsonAsync("/internal/chat-runs", new
        { workflowId = "wf-none", nodeId = "chat", sessionId = "chat-1", text = "?" });
        Assert.Equal(HttpStatusCode.NotFound, unknownWorkflow.StatusCode);

        var unknownSession = await client.PostAsJsonAsync("/internal/chat-runs", new
        { workflowId = "wf-val", nodeId = "chat", sessionId = "chat-none", text = "?" });
        Assert.Equal(HttpStatusCode.NotFound, unknownSession.StatusCode);
    }

    [Fact]
    public async Task Public_chat_endpoints_and_widget_moved_to_chatgateway()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/widget")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/api/v1/chats/chat-1/history")).StatusCode);
    }
}
