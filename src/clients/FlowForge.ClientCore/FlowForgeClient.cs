// REST-клиент FlowForge (Gateway /api/v1) поверх HttpClient — для MAUI и тестов
// (HttpMessageHandler инжектится: fake в тестах, реальный в приложении).
using System.Net.Http.Json;
using System.Text.Json;

namespace FlowForge.ClientCore;

public sealed class ApiError(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class FlowForgeClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly string _token;

    public FlowForgeClient(HttpClient http, string token = "")
    {
        _http = http;
        _token = token;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Get, path);
        return await SendAsync<T>(request, ct);
    }

    private async Task<T> PostAsync<T>(string path, object? body, CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Post, path);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        return await SendAsync<T>(request, ct);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (!string.IsNullOrEmpty(_token))
            request.Headers.Authorization = new("Bearer", _token);
        return request;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new ApiError(
                string.IsNullOrWhiteSpace(body) ? $"HTTP {(int)response.StatusCode}" : body,
                (int)response.StatusCode);
        }
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
            return default(T) ?? Activator.CreateInstance<T>();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? Activator.CreateInstance<T>();
    }

    // ── Каталог блоков
    public Task<List<BlockDescriptor>> ListBlocksAsync(CancellationToken ct = default)
        => GetAsync<List<BlockDescriptor>>("/api/v1/blocks", ct);

    // ── Сценарии
    public Task<List<WorkflowListItem>> ListWorkflowsAsync(CancellationToken ct = default)
        => GetAsync<List<WorkflowListItem>>("/api/v1/workflows", ct);

    public Task<WorkflowDsl> GetWorkflowAsync(string id, CancellationToken ct = default)
        => GetAsync<WorkflowDsl>($"/api/v1/workflows/{Uri.EscapeDataString(id)}", ct);

    public Task<JsonElement> CreateWorkflowAsync(WorkflowDsl dsl, CancellationToken ct = default)
        => PostAsync<JsonElement>("/api/v1/workflows", dsl, ct);

    public Task<JsonElement> PutWorkflowAsync(string id, WorkflowDsl dsl, CancellationToken ct = default)
        => PutAsync<JsonElement>($"/api/v1/workflows/{Uri.EscapeDataString(id)}", dsl, ct);

    private async Task<T> PutAsync<T>(string path, object body, CancellationToken ct = default)
    {
        using var request = CreateRequest(HttpMethod.Put, path);
        request.Content = JsonContent.Create(body, options: Json);
        return await SendAsync<T>(request, ct);
    }

    // ── Запуски
    public Task<JsonElement> StartRunAsync(string workflowId, string? environment = null,
        IReadOnlyDictionary<string, object?>? parameters = null, CancellationToken ct = default)
        => PostAsync<JsonElement>("/api/v1/runs",
            new { workflowId, environment, @params = parameters }, ct);

    public Task<RunResponse> GetRunAsync(string runId, CancellationToken ct = default)
        => GetAsync<RunResponse>($"/api/v1/runs/{Uri.EscapeDataString(runId)}", ct);

    public Task<RunsPage> ListRunsAsync(string? workflowId = null, string? status = null,
        int page = 1, int pageSize = 25, CancellationToken ct = default)
    {
        var query = $"?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrEmpty(workflowId)) query += $"&workflowId={Uri.EscapeDataString(workflowId)}";
        if (!string.IsNullOrEmpty(status)) query += $"&status={Uri.EscapeDataString(status)}";
        return GetAsync<RunsPage>($"/api/v1/runs{query}", ct);
    }

    public Task<JsonElement> CancelRunAsync(string runId, CancellationToken ct = default)
        => PostAsync<JsonElement>($"/api/v1/runs/{Uri.EscapeDataString(runId)}/cancel", null, ct);

    public Task<RunResponse> ResumeRunAsync(string runId, CancellationToken ct = default)
        => PostAsync<RunResponse>($"/api/v1/runs/{Uri.EscapeDataString(runId)}/resume", null, ct);

    // ── Выражения
    public Task<ExpressionEvaluateResponse> EvaluateExpressionAsync(string expression,
        object? json = null, CancellationToken ct = default)
        => PostAsync<ExpressionEvaluateResponse>("/api/v1/expressions/evaluate",
            new { expression, json = json ?? new { } }, ct);

    // ── Креды (write-only §7)
    public Task<List<CredentialDescriptor>> ListCredentialsAsync(CancellationToken ct = default)
        => GetAsync<List<CredentialDescriptor>>("/api/v1/credentials", ct);

    public Task<JsonElement> UpsertCredentialAsync(string id, string kind,
        Dictionary<string, string> fields, CancellationToken ct = default)
        => PutAsync<JsonElement>($"/api/v1/credentials/{Uri.EscapeDataString(id)}",
            new { kind, fields }, ct);

    // ── Вебхуки (§18-27)
    public Task<List<WebhookRouteDto>> ListWebhookRoutesAsync(CancellationToken ct = default)
        => GetAsync<List<WebhookRouteDto>>("/api/v1/webhooks", ct);
}
