using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Item — единица данных (§1.2 ТЗ): JSON-документ, ссылки на бинарные данные, lineage.</summary>
public sealed class Item(JsonObject json)
{
    public JsonObject Json { get; } = json;

    /// <summary>Ссылки на бинарные данные (BinaryStore ref, не сами байты).</summary>
    public IReadOnlyList<string> BinaryRefs { get; init; } = [];

    /// <summary>Происхождение item (lineage): из какого блока/порта пришёл.</summary>
    public IReadOnlyList<LineageEntry> Lineage { get; init; } = [];

    /// <summary>Иммутабельная трансформация JSON (как в примере §5.2: item.WithJson(...)).
    /// Колбэк может вернуть объект (выражение-присваивание возвращает JsonNode? — тоже допустимо).</summary>
    public Item WithJson(Func<JsonObject, JsonNode?> mutate)
    {
        var copy = Json.DeepClone() as JsonObject ?? [];
        var mutated = mutate(copy) as JsonObject ?? copy;
        return new Item(mutated) { BinaryRefs = BinaryRefs, Lineage = Lineage };
    }

    public Item WithLineage(string blockId, string port)
        => new(Json) { BinaryRefs = BinaryRefs, Lineage = [.. Lineage, new LineageEntry(blockId, port)] };
}

public sealed record LineageEntry(string BlockId, string Port);

/// <summary>Batch — партия Items, вход или выход порта (§1.2).</summary>
public sealed class Batch(IEnumerable<Item>? items)
{
    public IReadOnlyList<Item> Items { get; } = [.. (items ?? [])];

    public static Batch Empty { get; } = new([]);

    public bool IsEmpty => Items.Count == 0;

    public Batch With(IEnumerable<Item> items) => new([.. items]);
}

/// <summary>Результат блока: items по портам (§5.1) + исход для конвейера §12.</summary>
public sealed record BlockResult(
    IReadOnlyDictionary<string, List<Item>>? Ports = null,
    BlockOutcome Outcome = BlockOutcome.Ok,
    string? ExternalId = null,
    string? ErrorCode = null)
{
    /// <summary>Порты: имя порта → items (напр. "main", "error").</summary>
    public IReadOnlyDictionary<string, List<Item>> EffectivePorts
        => Ports ?? new Dictionary<string, List<Item>>();

    public bool IsSuccess => Outcome is BlockOutcome.Ok or BlockOutcome.NoData;

    public static BlockResult Ok(params Item[] items) => new(
        new Dictionary<string, List<Item>> { ["main"] = [.. items] });

    public static BlockResult Empty() => new(null, BlockOutcome.NoData);
}

public enum BlockOutcome
{
    Ok,
    NoData,
    Failed
}
