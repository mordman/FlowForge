using System.Text.Json.Nodes;

namespace FlowForge.Sdk;

/// <summary>
/// Item — единица данных (аналог n8n item, §1.2). Lineage обязателен: чекпойнты, retry-from-node, fan-in.
/// </summary>
public sealed record Item(
    string ItemId,
    JsonObject Json,
    IReadOnlyDictionary<string, BinaryRef>? Binary,
    Lineage Lineage)
{
    /// <summary>Неизменяемое (immutable) обогащение json-части item — для блоков-трансформеров.</summary>
    public Item WithJson(Action<JsonObject> mutate)
    {
        var clone = Json.DeepClone() ?? new JsonObject();
        mutate(clone);
        return this with { Json = clone };
    }
}

/// <summary>Ссылка на бинарный объект в BinaryStore; в БД — только ссылки, никогда байты (§1.3).</summary>
public sealed record BinaryRef(
    string Id,
    string TenantId,
    string FileName,
    string Mime,
    long Size,
    string Sha256,
    string StorageKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    int RefCount = 1,
    string? EncryptionKeyId = null);

/// <summary>Происхождение item: runId, источник, родители (Merge/Join), attempt.</summary>
public sealed record Lineage(
    string RunId,
    string? SourceNodeId,
    string? SourceItemId,
    IReadOnlyList<string> Parents,
    int Attempt);

/// <summary>Batch — единица планирования (§1.1); items приходят по data-ребру.</summary>
public sealed record Batch(
    string BatchId,
    IReadOnlyList<Item> Items,
    string? SourceEdge)
{
    public static Batch Empty(string batchId) => new(batchId, Array.Empty<Item>(), null);
    public int Count => Items.Count;
    public bool IsEmpty => Items.Count == 0;
}

/// <summary>
/// Результат блока: items по именованным портам (main / error / ...).
/// Outcome — «success» | «error» — для метрик и аудита (§12 MetricsTracingMiddleware).
/// </summary>
public sealed record BlockResult(
    IReadOnlyDictionary<string, IReadOnlyList<Item>> Ports,
    string Outcome = "success")
{
    public static BlockResult Single(IReadOnlyList<Item> items, string port = "main") =>
        new(new Dictionary<string, IReadOnlyList<Item>> { [port] = items });

    public static BlockResult Empty(string port = "main") => Single(new List<Item>(), port);

    /// <summary>Error-item для onError=continueRegularOutput / continueErrorOutput (§1.4).</summary>
    public static BlockResult ErrorItem(
        string code, string message, string blockId,
        IReadOnlyList<Item>? input = null, string port = "error")
    {
        var json = new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
                ["blockId"] = blockId
            }
        };
        // Линия наследуется от первого входного item — ветка продолжается.
        var lineage = input is { Count: > 0 }
            ? input[0].Lineage
            : new Lineage("unknown", null, null, Array.Empty<string>(), 0);
        var item = new Item($"it_err_{Guid.NewGuid():N}", json, null, lineage);
        return new(new Dictionary<string, IReadOnlyList<Item>> { [port] = new[] { item } }, "error");
    }
}
