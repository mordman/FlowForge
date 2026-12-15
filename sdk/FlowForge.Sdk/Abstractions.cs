namespace FlowForge.Sdk;

/// <summary>
/// Контракт блока (§5.1): в ExecuteAsync — только бизнес-логика;
/// таймауты/retry/идемпотентность/чекпойнты добавляет конвейер middleware (§12).
/// </summary>
public interface IBlock
{
    string TypeId { get; }

    string Version { get; }

    BlockSchema Schema { get; }

    Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct);
}

/// <summary>Middleware конвейера блока; порядок фиксируется в BlockPipelineBuilder (§12).</summary>
public interface IBlockMiddleware
{
    Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct);
}

/// <summary>Делегат следующего слоя конвейера.</summary>
public delegate Task<BlockResult> BlockDelegate(BlockContext ctx, CancellationToken ct);

/// <summary>Запись в каталоге блоков (результат services.AddBlock&lt;T&gt;()).</summary>
public sealed record BlockRegistration(string TypeId, string Version, Type BlockType);

/// <summary>[Block] — декларативная регистрация блока (пример §5.2).</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class BlockAttribute(string typeId, string version) : Attribute
{
    public string TypeId { get; } = typeId;
    public string Version { get; } = version;
    public string? Category { get; set; }
    public string? DisplayName { get; set; }
}
