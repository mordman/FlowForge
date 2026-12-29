using System.Collections.Concurrent;

namespace FlowForge.Blocks;

/// <summary>Значение учётной записи: подставляется в runtime, никогда не логируется и не сериализуется в DSL.</summary>
public sealed record ResolvedCredential(
    string Ref,
    string Kind,                 // httpBasic | oauth2 | apiKey | …
    IReadOnlyDictionary<string, string> Fields)
{
    public string? this[string name] => Fields.GetValueOrDefault(name);
}

/// <summary>Разрешитель ссылок вида "cred://…" (§7 CredentialHub, write-only).</summary>
public interface ICredentialResolver
{
    Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct);
}

/// <summary>BinaryStore (§1.3): binary по ссылке, дедупликация/TTL — на стороне сервиса.</summary>
public interface IBinaryStore
{
    Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct);
    Task<Stream> GetAsync(string reference, CancellationToken ct);
    Task DeleteAsync(string reference, CancellationToken ct);
}

/// <summary>Фабрика подключений БД для DB-блоков (§4.14): только параметризованные команды.</summary>
public interface IDbProviderFactory
{
    System.Data.Common.DbConnection Create(string provider, string connectionString);
}

/// <summary>
/// Фабрика HTTP-клиентов для NET-блоков (аналог Microsoft.Extensions.Http, своя — чтобы
/// Abstractions не тянули зависимость; анти-SSRF allowlist настраивается реализацией, §13).
/// </summary>
public interface IHttpClientFactory
{
    HttpClient CreateClient(string name);
}

/// <summary>Область видимости переменных (§1.7): run / workflowStatic / project / env.
/// B3 (аудит 2026-12-29): ConcurrentDictionary вместо Dictionary + Snapshot() возвращает копию:
/// параллельные волны не мутируют общий словарь и не читают живой словарь на записи.</summary>
public sealed class VariableScope
{
    private readonly ConcurrentDictionary<string, (object? Value, string Scope)> _values = new();

    public bool TryGet(string name, out object? value)
    {
        if (_values.TryGetValue(name, out var entry)) { value = entry.Value; return true; }
        value = null;
        return false;
    }

    public void Set(string name, object? value, string scope = "run")
        => _values[name] = (value, scope);

    public string? ScopeOf(string name) => _values.GetValueOrDefault(name).Scope;

    /// <summary>Снимок всех переменных с их областями (для $vars в выражениях §2) — копия.</summary>
    public IReadOnlyDictionary<string, (object? Value, string Scope)> Snapshot()
        => _values.ToDictionary(kv => kv.Key, kv => kv.Value);

    /// <summary>Ветка run-переменных: копия для параллельных веток Run.</summary>
    public VariableScope ForkRunScope()
    {
        var fork = new VariableScope();
        foreach (var (name, (value, scope)) in _values)
            if (scope == "run") fork.Set(name, value, scope);
        return fork;
    }
}
