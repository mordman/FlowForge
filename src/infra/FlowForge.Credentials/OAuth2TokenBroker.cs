using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace FlowForge.Credentials;

/// <summary>Лизинг OAuth2-токена от брокера (§7).</summary>
public sealed record OAuthTokenLease(
    string AccessToken, DateTimeOffset ExpiresAt, string? RefreshToken = null);

/// <summary>
/// OAuth2-брокер (§7): централизованно получает и кэширует access-токены для кредов
/// с полями tokenUrl + clientId. Grant: client_credentials; при поле refreshToken —
/// refresh_token (ротация: новый refresh возвращается и пишется назад в хаб).
/// Аутентификация клиента — Basic (clientId:clientSecret), как AUN.OAuth2ClientCredentials.
/// Кэш — по ссылке креда, раннее обновление за 60 с (или половина lifetime коротких токенов).
/// </summary>
public interface IOAuth2TokenBroker
{
    Task<OAuthTokenLease> ResolveTokenAsync(
        string credentialRef, IReadOnlyDictionary<string, string> fields, CancellationToken ct);
}

public sealed class OAuth2TokenBroker(Func<HttpClient>? clientFactory = null) : IOAuth2TokenBroker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Func<HttpClient> _clientFactory =
        clientFactory ?? (static () => new HttpClient());
    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);

    private sealed record Entry(OAuthTokenLease Lease, SemaphoreSlim Gate);

    public async Task<OAuthTokenLease> ResolveTokenAsync(
        string credentialRef, IReadOnlyDictionary<string, string> fields, CancellationToken ct)
    {
        var entry = _cache.GetOrAdd(credentialRef, static r => new Entry(
            new OAuthTokenLease("", DateTimeOffset.MinValue), new SemaphoreSlim(1, 1)));

        // быстрый путь: валидный токен без блокировки
        if (DateTimeOffset.UtcNow < entry.Lease.ExpiresAt && entry.Lease.AccessToken.Length > 0)
            return entry.Lease;

        await entry.Gate.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow < entry.Lease.ExpiresAt && entry.Lease.AccessToken.Length > 0)
                return entry.Lease;   // другой поток успел обновить

            var lease = await FetchAsync(fields, ct);
            _cache[credentialRef] = entry with { Lease = lease };
            return lease;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async Task<OAuthTokenLease> FetchAsync(
        IReadOnlyDictionary<string, string> fields, CancellationToken ct)
    {
        var tokenUrl = fields.GetValueOrDefault("tokenUrl")
            ?? throw new InvalidOperationException(
                "OAuth2TokenBroker: в креде нет tokenUrl (кред не является OAuth2)");
        var clientId = fields.GetValueOrDefault("clientId")
            ?? throw new InvalidOperationException("OAuth2TokenBroker: в креде нет clientId");

        var grant = fields.TryGetValue("refreshToken", out var refreshToken)
            ? ("refresh_token", refreshToken)
            : ("client_credentials", null);

        var form = new Dictionary<string, string> { ["grant_type"] = grant.Item1 };
        if (refreshToken is { Length: > 0 })
            form["refresh_token"] = refreshToken;
        if (fields.TryGetValue("scope", out var scope) && scope.Length > 0)
            form["scope"] = scope;

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
        {
            Content = new FormUrlEncodedContent(form),
        };
        if (fields.TryGetValue("clientSecret", out var clientSecret) && clientSecret.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(
                        Uri.EscapeDataString(clientId) + ":" + Uri.EscapeDataString(clientSecret))));

        using var client = _clientFactory();
        using var response = await client.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"OAuth2TokenBroker: token endpoint {tokenUrl} вернул " +
                $"{(int)response.StatusCode}: {Truncate(body)}");

        var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body, JsonOptions)
            ?? throw new InvalidOperationException("OAuth2TokenBroker: пустой ответ token endpoint");
        if (!payload.TryGetValue("access_token", out var accessToken) || string.IsNullOrEmpty(accessToken.GetString()))
            throw new InvalidOperationException("OAuth2TokenBroker: в ответе нет access_token");

        var expiresIn = payload.TryGetValue("expires_in", out var expires)
            && expires.TryGetInt32(out var seconds) && seconds > 0
                ? seconds
                : 3600;
        var margin = Math.Min(60, Math.Max(1, expiresIn / 2));   // раннее обновление
        var rotated = payload.TryGetValue("refresh_token", out var newRefresh)
            ? newRefresh.GetString()
            : null;

        return new OAuthTokenLease(
            accessToken.GetString()!,
            DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, expiresIn - margin)),
            rotated);
    }

    private static string Truncate(string body)
        => body.Length <= 200 ? body : body[..200] + "…";
}
