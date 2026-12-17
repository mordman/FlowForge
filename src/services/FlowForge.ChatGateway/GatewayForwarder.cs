using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.ChatGateway;

/// <summary>Связь ChatGateway → Gateway: валидация чат-триггера и запуск run
/// (движок и репозиторий сценариев живут в Gateway, §8).</summary>
public sealed class GatewayForwarder(System.Net.Http.IHttpClientFactory http, IConfiguration config)
{
    private string GatewayUrl => (config["FlowForge:GatewayUrl"] ?? "http://localhost:8080").TrimEnd('/');

    public async Task<bool> ChatTriggerExistsAsync(
        string workflowId, string nodeId, CancellationToken ct)
    {
        using var client = http.CreateClient("chats");
        using var response = await client.GetAsync(
            $"{GatewayUrl}/internal/chat-triggers/{workflowId}/{nodeId}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Запуск run по сообщению пользователя; null — сценарий не найден.</summary>
    public async Task<string?> StartChatRunAsync(
        string workflowId, string nodeId, string sessionId, string text, CancellationToken ct)
    {
        using var client = http.CreateClient("chats");
        using var response = await client.PostAsync(
            $"{GatewayUrl}/internal/chat-runs",
            new StringContent(new JsonObject
            {
                ["workflowId"] = workflowId,
                ["nodeId"] = nodeId,
                ["sessionId"] = sessionId,
                ["text"] = text,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if ((int)response.StatusCode == 404)
            return null;
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();
        return body["runId"]?.ToString();
    }
}
