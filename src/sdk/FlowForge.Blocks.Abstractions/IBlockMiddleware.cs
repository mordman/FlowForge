namespace FlowForge.Blocks;

/// <summary>Делегат следующего шага конвейера (§12).</summary>
public delegate Task<BlockResult> BlockDelegate(BlockContext ctx, CancellationToken ct);

/// <summary>Middleware конвейера исполнения блока. Порядок фиксирован §12 и тестом.</summary>
public interface IBlockMiddleware
{
    Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct);
}

/// <summary>
/// Канонический порядок §12 (10 middleware). Изменение порядка — только через ADR.
/// Тест конвейера сверяет фактическую цепочку с <see cref="CanonicalNames"/>.
/// </summary>
public static class BlockPipelineOrder
{
    public static readonly string[] CanonicalNames =
    [
        "CorrelationLogging",
        "MetricsTracing",
        "Audit",
        "Permission",
        "Validation",
        "IdempotencyCache",
        "Timeout",
        "Resilience",
        "EffectJournalOutbox",
        "Checkpoint",
    ];
}
