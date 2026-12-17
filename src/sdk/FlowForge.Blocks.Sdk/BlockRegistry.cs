using System.Reflection;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Дескриптор блока для каталога: GET /api/v1/blocks (Приложение А).</summary>
public sealed record BlockDescriptor(
    string TypeId,
    string Version,
    string? Category,
    string? DisplayName,
    JsonObject Schema);

/// <summary>
/// Runtime-реестр блоков: все зарегистрированные IBlock (DI) индексируются по TypeId.
/// Новый блок = класс + JSON Schema + регистрация, без правок ядра (§4).
/// </summary>
public sealed class BlockRegistry(IEnumerable<IBlock> blocks)
{
    private readonly Dictionary<string, IBlock> _byType =
        blocks.ToDictionary(b => b.TypeId, StringComparer.Ordinal);

    public IBlock Resolve(string typeId)
        => _byType.TryGetValue(typeId, out var block)
            ? block
            : throw new KeyNotFoundException($"Блок '{typeId}' не зарегистрирован");

    public bool Exists(string typeId) => _byType.ContainsKey(typeId);

    /// <summary>Регистрация блока после построения (внешние пакеты §5.4).</summary>
    public void Add(IBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (!_byType.TryAdd(block.TypeId, block))
            throw new InvalidOperationException($"блок '{block.TypeId}' уже зарегистрирован");
    }

    public IReadOnlyList<BlockDescriptor> List()
        => [.. _byType.Values
            .OrderBy(b => b.TypeId, StringComparer.Ordinal)
            .Select(Describe)];

    private static BlockDescriptor Describe(IBlock block)
    {
        var attr = block.GetType().GetCustomAttribute<BlockAttribute>();
        return new BlockDescriptor(
            block.TypeId, block.Version, attr?.Category, attr?.DisplayName,
            block.Schema.Json.DeepClone().AsObject());
    }
}
