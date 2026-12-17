using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.Blocks.Std;

/// <summary>Vault по HTTP (HashiCorp-стиль: GET {baseUrl}/v1/secret/data/{path} →
/// data.data.{поля}); токен — из конфига платформы, не из DSL. Тесты — фейк IVaultClient.</summary>
public sealed class HttpVaultClient(IHttpClientFactory http) : IVaultClient
{
    public async Task<VaultSecret> GetSecretAsync(string path, CancellationToken ct = default)
    {
        using var client = http.CreateClient("vault");
        using var response = await client.GetAsync(
            $"/v1/secret/data/{path.TrimStart('/')}", ct);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!.AsObject();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in body["data"]?["data"]?.AsObject() ?? [])
            if (value is not null)
                fields[key] = value.ToString();
        return new VaultSecret(path, fields);
    }
}

/// <summary>Фабрика-минимум для HttpVaultClient, если хост не зарегистрировал
/// свою (Gateway регистрирует реальную — TryAdd не перебьёт).</summary>
public sealed class BasicHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new();
}

/// <summary>Метрики в памяти: имя+теги → значения; Snapshot — для тестов/диагностики.</summary>
public sealed class InMemoryMetrics : IMetricsRecorder
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (double Sum, long Count, double Last)> _values = new(StringComparer.Ordinal);

    public void Increment(string name, double delta = 1, IReadOnlyDictionary<string, string>? tags = null)
    {
        lock (_lock)
        {
            var key = Key(name, tags);
            var current = _values.GetValueOrDefault(key);
            _values[key] = (current.Sum + delta, current.Count + 1, current.Sum + delta);
        }
    }

    public void Gauge(string name, double value, IReadOnlyDictionary<string, string>? tags = null)
    {
        lock (_lock)
        {
            var key = Key(name, tags);
            _values[key] = _values.GetValueOrDefault(key) is { } v
                ? (v.Sum, v.Count, value)
                : (value, 1, value);
        }
    }

    public void Observe(string name, double value, IReadOnlyDictionary<string, string>? tags = null)
    {
        lock (_lock)
        {
            var key = Key(name, tags);
            var current = _values.GetValueOrDefault(key);
            _values[key] = (current.Sum + value, current.Count + 1, value);
        }
    }

    public JsonObject Snapshot()
    {
        lock (_lock)
        {
            var json = new JsonObject();
            foreach (var (key, value) in _values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                json[key] = new JsonObject
                {
                    ["sum"] = value.Sum,
                    ["count"] = value.Count,
                    ["last"] = value.Last,
                };
            return json;
        }
    }

    private static string Key(string name, IReadOnlyDictionary<string, string>? tags)
    {
        if (tags is null || tags.Count == 0) return name;
        var suffix = string.Join(",", tags.OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => $"{t.Key}={t.Value}"));
        return $"{name}|{suffix}";
    }
}
