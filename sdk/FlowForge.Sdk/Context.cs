using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;

namespace FlowForge.Sdk;

/// <summary>Области видимости переменных сценария (§1.7).</summary>
public enum VariableScopeKind
{
    Run,
    WorkflowStatic, // persistent per workflow (аналог n8n static data)
    Project,
    Env
}

public interface IVariableScope
{
    object? Get(VariableScopeKind scope, string name);

    void Set(VariableScopeKind scope, string name, object? value);
}

/// <summary>Just-in-time резолвинг секретов на воркере (§7): ссылки cred:// и secret://.</summary>
public interface ICredentialResolver
{
    ValueTask<CredentialSecrets> ResolveAsync(string credentialRef, CancellationToken ct);
}

public sealed record CredentialSecrets(string Scheme, IReadOnlyDictionary<string, string> Values);

/// <summary>BinaryStore: дедуп по sha256 в рамках тенанта, refCount, TTL, signed-URL ≤ 15 мин (§1.3).</summary>
public interface IBinaryStore
{
    ValueTask<BinaryRef> UploadStreamAsync(Stream stream, BinaryUploadMeta meta, CancellationToken ct);

    ValueTask<Stream> OpenReadAsync(BinaryRef binaryRef, CancellationToken ct);

    ValueTask<string> CreateSignedUrlAsync(BinaryRef binaryRef, TimeSpan ttl, CancellationToken ct);
}

public sealed record BinaryUploadMeta(string FileName, string? MimeType, string TenantId, TimeSpan? Ttl);

/// <summary>Фабрика БД-подключений; строки подключения — только через CredentialHub (§4.14).</summary>
public interface IDbProviderFactory
{
    ValueTask<System.Data.Common.DbConnection> OpenRelationalAsync(
        string credentialRef, bool readOnly, CancellationToken ct);
}

/// <summary>JSON Schema конфига блока; автогенерация формы параметров (§6 dxForm).</summary>
public sealed record BlockSchema(string TypeId, JsonObject JsonSchema)
{
    private static readonly ConcurrentDictionary<string, BlockSchema> Cache = new();

    public static BlockSchema FromJson(string typeId, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        return Cache.GetOrAdd(typeId, _ => new BlockSchema(
            typeId,
            JsonNode.Parse(json) as JsonObject ?? new JsonObject()));
    }

    /// <summary>Загрузка встроенного ресурса сборки блока (§5.2: BlockSchema.FromResource).</summary>
    public static BlockSchema FromResource(Assembly assembly, string typeId, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{resourceName}' not found in {assembly.GetName().Name}");
        using var reader = new StreamReader(stream);
        return FromJson(typeId, reader.ReadToEnd());
    }
}

/// <summary>
/// Контекст исполнения блока (§5.1). Инфраструктуру блок получает через абстракции —
/// сквозную функциональность добавляет конвейер (§12).
/// </summary>
public sealed record BlockContext(
    string RunId,
    string BlockId,
    string TenantId,
    string WorkflowId,
    string BlockType,
    int RunIndex,
    int Attempt,
    Batch Input,
    JsonObject Config,
    IVariableScope Vars,
    ICredentialResolver Credentials,
    IBinaryStore Binary,
    IDbProviderFactory Db,
    IHttpClientFactory Http,
    CancellationToken Ct)
{
    /// <summary>Теги метрик/логов — только allow-list лейблов (§11.3): без run.id/block.id.</summary>
    public KeyValuePair<string, object?>[] Tags(string outcome, string? reason = null)
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("block.type", BlockType),
            new("workflow", WorkflowId),
            new("outcome", outcome)
        };
        if (reason is not null)
        {
            tags.Add(new("reason", reason));
        }
        return tags.ToArray();
    }
}
