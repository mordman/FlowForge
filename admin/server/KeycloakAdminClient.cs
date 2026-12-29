using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FlowForge.AdminPanel;

// M7 (ADR-0008): Keycloak Admin REST — сервисная учётка (опционально). Включается конфигом
// AdminPanel:Keycloak:AdminClientId/AdminClientSecret (клиент с правом manage-users); без них
// эндпоинты панели возвращают 501 KEYCLOAK_NOT_CONFIGURED. Сервисный токен (client_credentials)
// кешируется до истечения срока. Файл чинит компиляцию admin/server: Program.cs инъекцирует
// KeycloakAdminClient, тип которого ранее отсутствовал в репозитории (PR #50/#51, вне sln/CI).
// Follow-up C: список пользователей дополнен realm-ролями (role-mappings) — матрица ролей в UI.

/// <summary>Сервисная учётка Keycloak не настроена (AdminPanel:Keycloak:AdminClientId/Secret).</summary>
public sealed class KeycloakNotConfiguredException : Exception
{
    public KeycloakNotConfiguredException()
        : base("Keycloak Admin REST не настроен: задайте AdminPanel:Keycloak:AdminClientId/AdminClientSecret")
    {
    }
}

/// <summary>Пользователь realm с realm-ролями — для матрицы ролей панели.</summary>
public sealed record KeycloakUser(
    string Id, string Username, string? Email, bool Enabled, IReadOnlyList<string> Roles);

/// <summary>S12 (аудит 2026-12-29): роль realm не найдена в Keycloak — 404 вместо голого 500.</summary>
public sealed class KeycloakRoleNotFoundException : Exception
{
    public KeycloakRoleNotFoundException(string role)
        : base($"роль realm «{role}» не найдена в Keycloak")
    {
    }
}

/// <summary>Клиент Keycloak Admin REST (typed client: AddHttpClient&lt;KeycloakAdminClient&gt;()).</summary>
public sealed class KeycloakAdminClient
{
    private readonly HttpClient _http;
    private readonly string? _realm;
    private readonly string? _clientId;
    private readonly string? _clientSecret;

    private readonly object _sync = new();
    private string? _serviceToken;
    private DateTimeOffset _tokenExpires = DateTimeOffset.MinValue;

    public KeycloakAdminClient(HttpClient http, IConfiguration config)
    {
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(30);   // S12 (аудит 2026-12-29): было 100 с по умолчанию — зависшая панель на полторы минуты
        _clientId = config["AdminPanel:Keycloak:AdminClientId"];
        _clientSecret = config["AdminPanel:Keycloak:AdminClientSecret"];
        var authority = config["AdminPanel:Keycloak:Authority"]?.TrimEnd('/');
        var idx = authority?.IndexOf("/realms/", StringComparison.Ordinal) ?? -1;
        if (authority is { Length: > 0 } && idx > 0)
        {
            _realm = authority[(idx + "/realms/".Length)..];
            _http.BaseAddress = new Uri(authority[..idx] + "/");
        }
    }

    private bool Configured
        => _realm is { Length: > 0 } && _clientId is { Length: > 0 } && _clientSecret is { Length: > 0 };

    private string RealmOrThrow()
        => Configured ? _realm! : throw new KeycloakNotConfiguredException();

    // ── сервисный токен (client_credentials, кеш до истечения) ───────────────

    private async Task<string> GetServiceTokenAsync()
    {
        if (!Configured)
            throw new KeycloakNotConfiguredException();
        lock (_sync)
        {
            if (_serviceToken is { Length: > 0 } && DateTimeOffset.UtcNow < _tokenExpires.AddMinutes(-1))
                return _serviceToken;
        }

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _clientId!,
            ["client_secret"] = _clientSecret!,
        });
        using var response = await _http.PostAsync($"realms/{_realm}/protocol/openid-connect/token", form);
        response.EnsureSuccessStatusCode();   // Keycloak недоступен / учётка отвергнута
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Keycloak: пустой access_token");
        var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp)
                        && exp.ValueKind == JsonValueKind.Number
            ? exp.GetDouble()
            : 60;

        lock (_sync)
        {
            _serviceToken = token;
            _tokenExpires = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        }
        return token;
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, $"admin/realms/{RealmOrThrow()}/{url.TrimStart('/')}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetServiceTokenAsync());
        return request;
    }

    // ── панель: пользователи realm и роли ────────────────────────────────────

    /// <summary>
    /// Список пользователей realm (max=100) с их realm-ролями (role-mappings):
    /// id/username/email/enabled/roles. Роли читаются отдельным запросом на пользователя —
    /// панель внутренняя, пользователей в realm немного; при сбое role-mappings
    /// пользователь не теряется (роли — пустые).
    /// </summary>
    public async Task<IReadOnlyList<KeycloakUser>> ListUsersAsync()
    {
        using var request = await RequestAsync(HttpMethod.Get, "users?max=100");
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var parsed = new List<(string Id, string Username, string? Email, bool Enabled)>();
        foreach (var u in doc.RootElement.EnumerateArray())
            parsed.Add((
                Id: u.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                Username: u.TryGetProperty("username", out var name) ? name.GetString() ?? "" : "",
                Email: u.TryGetProperty("email", out var email) ? email.GetString() : null,
                Enabled: u.TryGetProperty("enabled", out var enabled) && enabled.GetBoolean()));

        // S12 (аудит 2026-12-29): bulk-эндпоинта «пользователи с ролями» у Keycloak нет — N+1
        // неизбежен, но параллелим с ограничением (8): 100 пользователей ≈ 13 волн вместо 100 подряд;
        // сбой role-mappings не теряет пользователя (роли — пустые)
        using var gate = new SemaphoreSlim(8);
        var roles = new System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<string>>();
        await Task.WhenAll(parsed.Select(async u =>
        {
            if (u.Id.Length == 0)
                return;
            await gate.WaitAsync();
            try { roles[u.Id] = await ListUserRolesAsync(u.Id); }
            finally { gate.Release(); }
        }));
        return [.. parsed.Select(u => new KeycloakUser(
            u.Id, u.Username, u.Email, u.Enabled, roles.GetValueOrDefault(u.Id) ?? []))];
    }

    /// <summary>Realm-роли пользователя (для матрицы панели); сбой — пустой список, не теряем пользователя.</summary>
    private async Task<IReadOnlyList<string>> ListUserRolesAsync(string userId)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"users/{userId}/role-mappings/realm");
        using var response = await _http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            return [];
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. doc.RootElement.EnumerateArray()
            .Where(r => r.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            .Select(r => r.GetProperty("name").GetString() ?? "")
            .Where(name => name.Length > 0)];
    }

    /// <summary>Назначить realm-роль пользователю (роль должна существовать в Keycloak).</summary>
    public async Task AssignRealmRoleAsync(string userId, string role)
    {
        var representation = await GetRoleRepresentationAsync(role);
        using var request = await RequestAsync(HttpMethod.Post, $"users/{userId}/role-mappings/realm");
        request.Content = JsonContent.Create(new[] { representation });
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Снять realm-роль у пользователя.</summary>
    public async Task RemoveRealmRoleAsync(string userId, string role)
    {
        var representation = await GetRoleRepresentationAsync(role);
        using var request = await RequestAsync(HttpMethod.Delete, $"users/{userId}/role-mappings/realm");
        request.Content = JsonContent.Create(new[] { representation });
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private async Task<Dictionary<string, object?>> GetRoleRepresentationAsync(string role)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"roles/{role}");
        using var response = await _http.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new KeycloakRoleNotFoundException(role);   // S12: 404 вместо EnsureSuccess → голый 500
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        return new Dictionary<string, object?>   // минимальное представление для role-mappings
        {
            ["id"] = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out var id)
                ? id.GetString()
                : null,
            ["name"] = role,
        };
    }
}
