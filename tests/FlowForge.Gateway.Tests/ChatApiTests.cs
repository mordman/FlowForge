using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowForge.GraphEngine;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace FlowForge.Gateway.Tests;

/// <summary>M2.4b — API чатов (§4.16): сессия виджета → сообщение пользователя →
/// запуск run (ChatTrigger) → ChatMessage-ответ в истории; страница виджета.</summary>
public sealed class ChatApiTests
{
    private static WebApplicationFactory<Program> CreateFactory()
        => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseSetting("FlowForge:ConnectionString",
                $"Data Source={Path.Combine(Path.GetTempPath(), $"ff-chat-{Guid.NewGuid():N}.db")}"));

    private static async Task<JsonObject> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode,
            $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
    }

    private static async Task<JsonArray> WaitForHistoryAsync(
        HttpClient client, string sessionId, int minCount)
    {
        for (var i = 0; i < 100; i++)
        {
            var response = await client.GetAsync($"/api/v1/chats/{sessionId}/history");
            if (response.IsSuccessStatusCode)
            {
                var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
                var messages = json["messages"]!.AsArray();
                if (messages.Count >= minCount)
                    return messages;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException($"история чата {sessionId} не набрала {minCount} сообщений");
    }

    private static JsonObject WorkflowDsl(string id)
        => JsonNode.Parse($$"""
            { "schemaVersion": "1.0",
              "metadata": { "id": "{{id}}", "name": "Чат-бот", "version": "1.0.0" },
              "graph": { "nodes": [
                  { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
                  { "id": "chat", "type": "INT.ChatTrigger", "version": "1.0.0",
                    "config": { "welcome": "Здравствуйте!" } },
                  { "id": "reply", "type": "INT.ChatMessage", "version": "1.0.0",
                    "config": { "text": "Принято: смотрю историю диалога" } },
                  { "id": "memory", "type": "INT.ChatMemory", "version": "1.0.0",
                    "config": { "mode": "buffer", "limit": 5 } } ],
                "edges": [
                  { "from": "start", "to": "chat" },
                  { "from": "chat", "to": "memory" },
                  { "from": "memory", "to": "reply" } ] } }
            """)!.AsObject();

    [Fact]
    public async Task Chat_message_starts_run_and_assistant_replies_to_history()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-chat"));

        var session = await PostAsync(client, "/api/v1/chats/wf-chat/chat", new { });
        var sessionId = (string)session["sessionId"]!;
        Assert.StartsWith("chat-", sessionId);
        Assert.Contains("/widget?workflowId=wf-chat", (string)session["widgetUrl"]!);

        var sent = await PostAsync(client, "/api/v1/chats/wf-chat/chat/messages",
            new { sessionId, text = "какой у вас тариф?" });
        Assert.NotNull(sent["runId"]);

        // ChatTrigger → ChatMemory → ChatMessage: пользователь + ответ ассистента в истории
        var history = await WaitForHistoryAsync(client, sessionId, 2);
        Assert.Equal("user", (string?)history[0]!["role"]);
        Assert.Equal("какой у вас тариф?", (string?)history[0]!["text"]);
        Assert.Equal("assistant", (string?)history[1]!["role"]);
        Assert.Equal("Принято: смотрю историю диалога", (string?)history[1]!["text"]);
    }

    [Fact]
    public async Task Chat_unknown_session_and_workflow_are_rejected()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await PostAsync(client, "/api/v1/workflows", WorkflowDsl("wf-chat-404"));

        var noChat = await client.PostAsJsonAsync("/api/v1/chats/wf-unknown/chat", new { });
        Assert.Equal(HttpStatusCode.NotFound, noChat.StatusCode);

        var noSession = await client.PostAsJsonAsync("/api/v1/chats/wf-chat-404/chat/messages",
            new { sessionId = "chat-unknown", text = "?" });
        Assert.Equal(HttpStatusCode.NotFound, noSession.StatusCode);

        var history = await client.GetAsync("/api/v1/chats/chat-unknown/history");
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
    }

    [Fact]
    public async Task Widget_page_is_served_without_external_deps()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var page = await client.GetStringAsync("/widget?workflowId=wf&nodeId=chat");

        Assert.Contains("FlowForge чат", page);
        Assert.Contains("/api/v1/chats/", page);      // долгий опрос истории + POST
        Assert.DoesNotContain("http://cdn", page);    // без внешних CDN
        Assert.DoesNotContain("https://cdn", page);
    }
}
