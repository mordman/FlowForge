using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Blocks;

/// <summary>
/// Конвейер исполнения блока (§12): упорядоченная цепочка middleware вокруг IBlock.
/// </summary>
public sealed class BlockPipeline(
    IReadOnlyList<(Type Type, Func<IServiceProvider, IBlockMiddleware> Factory)> middleware)
{
    /// <summary>
    /// Фактический порядок middleware (имена типов без суффикса Middleware) —
    /// тестируется против <see cref="BlockPipelineOrder.CanonicalNames"/> (§12).
    /// </summary>
    public IReadOnlyList<string> MiddlewareNames { get; } =
        [.. middleware.Select(m => m.Type.Name.Replace("Middleware", string.Empty))];

    /// <summary>Исполнить блок через конвейер: chain складывается от блока наружу.</summary>
    public async Task<BlockResult> ExecuteAsync(
        IServiceProvider services, IBlock block, BlockContext ctx, CancellationToken ct)
    {
        BlockDelegate terminal = (context, token) => block.ExecuteAsync(context, token);

        BlockDelegate chain = terminal;
        for (var i = middleware.Count - 1; i >= 0; i--)
        {
            var instance = middleware[i].Factory(services);
            var captured = chain;
            var current = instance;
            chain = (context, token) => current.InvokeAsync(context, captured, token);
        }

        return await chain(ctx, ct);
    }
}

/// <summary>Строитель конвейера: Use&lt;T&gt; в явном порядке; UseDefaults() = канон §12.</summary>
public sealed class BlockPipelineBuilder(IServiceCollection services)
{
    private readonly List<(Type Type, Func<IServiceProvider, IBlockMiddleware> Factory)> _middleware = [];

    public IServiceCollection Services { get; } = services;

    public BlockPipelineBuilder Use<TMiddleware>() where TMiddleware : class, IBlockMiddleware
    {
        Services.TryAddTransient<TMiddleware>();
        _middleware.Add((typeof(TMiddleware), sp => sp.GetRequiredService<TMiddleware>()));
        return this;
    }

    /// <summary>Канонический порядок §12 — 10 middleware. Изменение порядка = ADR.</summary>
    public BlockPipelineBuilder UseDefaults() => this
        .Use<CorrelationLoggingMiddleware>()
        .Use<MetricsTracingMiddleware>()
        .Use<AuditMiddleware>()
        .Use<PermissionMiddleware>()
        .Use<ValidationMiddleware>()
        .Use<IdempotencyCacheMiddleware>()
        .Use<TimeoutMiddleware>()
        .Use<ResilienceMiddleware>()
        .Use<EffectJournalOutboxMiddleware>()
        .Use<CheckpointMiddleware>();

    internal BlockPipeline Build() => new([.. _middleware]);
}
