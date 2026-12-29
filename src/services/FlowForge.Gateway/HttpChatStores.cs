using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>HTTP-адаптер IChatSessionStore → ChatGateway (§8): сессии живут в
/// отдельном сервисе; движок работает с тем же контрактом SDK.</summary>
public sealed class HttpChatSessionStore(IConfiguration config, System.Net.Http.IHttpClientFactory http)
    : IChatSessionStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string ChatGatewayUrl =>
        (config["FlowForge:ChatGatewayUrl"] ?? "http://localhost:8090").TrimEnd('/');

    /// <summary>B8 (аудит 2026-12-29): сервисный токен платформы — X-Internal-Token на каждый
    /// /internal-вызов ChatGateway (симметрично InternalGuard там).</summary>
    private void Authorize(HttpClient client)
    {
        if (config["Authentication:InternalSharedSecret"] is { Length: > 0 } token)
            client.DefaultRequestHeaders.Add("X-Internal-Token", token);
    }

    public async Task<ChatSession> CreateSessionAsync(
        string workflowId, string nodeId, string? title, CancellationToken ct = default)
    {
        using var client = http.CreateClient("chats");
        Authorize(client);
        using var response = await client.PostAsync(
            $"{ChatGatewayUrl}/internal/sessions",
            new StringContent(new JsonObject
            {
                ["workflowId"] = workflowId,
                ["nodeId"] = nodeId,
                ["title"] = title,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ChatSession>(Json, ct))!;
    }

    public async Task<ChatSession?> GetAsync(string sessionId, CancellationToken ct = default)
    {
        using var client = http.CreateClient("chats");
        Authorize(client);
        using var response = await client.GetAsync(
            $"{ChatGatewayUrl}/internal/sessions/{sessionId}", ct);
        if ((int)response.StatusCode == 404)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ChatSession>(Json, ct);
    }

    public async Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(
        string sessionId, CancellationToken ct = default)
    {
        using var client = http.CreateClient("chats");
        Authorize(client);
        using var response = await client.GetAsync(
            $"{ChatGatewayUrl}/internal/sessions/{sessionId}/history", ct);
        if ((int)response.StatusCode == 404)
            throw new KeyNotFoundException($"чат-сессия {sessionId} не найдена");
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();
        return body["messages"]!.Deserialize<ChatMessage[]>(Json)!;
    }

    public async Task AppendAsync(
        string sessionId, ChatMessage message, CancellationToken ct = default)
    {
        using var client = http.CreateClient("chats");
        Authorize(client);
        using var response = await client.PostAsync(
            $"{ChatGatewayUrl}/internal/sessions/{sessionId}/messages",
            new StringContent(new JsonObject
            {
                ["role"] = message.Role,
                ["text"] = message.Text,
                ["fileRef"] = message.FileRef,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
    }
}

/// <summary>HTTP-адаптер IChatNotifier → ChatGateway: доставка в SignalR-группу сессии.</summary>
public sealed class HttpChatNotifier(IConfiguration config, System.Net.Http.IHttpClientFactory http) : IChatNotifier
{
    private string ChatGatewayUrl =>
        (config["FlowForge:ChatGatewayUrl"] ?? "http://localhost:8090").TrimEnd('/');

    /// <summary>B8 (аудит 2026-12-29): сервисный токен платформы — симметрично HttpChatSessionStore.</summary>
    private void Authorize(HttpClient client)
    {
        if (config["Authentication:InternalSharedSecret"] is { Length: > 0 } token)
            client.DefaultRequestHeaders.Add("X-Internal-Token", token);
    }

    public async Task PublishAsync(
        string sessionId, ChatMessage message, CancellationToken ct = default)
    {
        using var client = http.CreateClient("chats");
        Authorize(client);
        using var response = await client.PostAsync(
            $"{ChatGatewayUrl}/internal/sessions/{sessionId}/notify",
            new StringContent(new JsonObject
            {
                ["role"] = message.Role,
                ["text"] = message.Text,
                ["fileRef"] = message.FileRef,
            }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();
    }
}
