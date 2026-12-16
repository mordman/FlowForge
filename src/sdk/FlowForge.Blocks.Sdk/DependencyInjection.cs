using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Blocks;

/// <summary>
/// Регистрация блока: services.AddBlock&lt;InnValidatorBlock&gt;() (§5.2).
/// Блок регистрируется синглтоном: stateless, thread-safe.
/// </summary>
public static class BlockRegistrationExtensions
{
    public static IServiceCollection AddBlock<TBlock>(this IServiceCollection services)
        where TBlock : class, IBlock
    {
        services.TryAddSingleton<TBlock>();
        // НЕ TryAdd: несколько AddBlock<T> должны дать несколько регистраций IBlock (BlockRegistry, M1)
        services.AddSingleton<IBlock>(sp => sp.GetRequiredService<TBlock>());
        return services;
    }
}

public static class BlockPipelineExtensions
{
    /// <summary>
    /// Регистрация конвейера §12 — форма из ТЗ:
    /// <code>
    /// services.AddBlockPipeline(p => p
    ///     .Use&lt;CorrelationLoggingMiddleware&gt;()
    ///     …
    ///     .Use&lt;CheckpointMiddleware&gt;());
    /// </code>
    /// или короткая: services.AddBlockPipeline(p => p.UseDefaults()).
    /// </summary>
    public static IServiceCollection AddBlockPipeline(
        this IServiceCollection services,
        Action<BlockPipelineBuilder> configure)
    {
        var builder = new BlockPipelineBuilder(services);
        configure(builder);
        var pipeline = builder.Build();
        services.TryAddSingleton(pipeline);
        // ctor-порты блоков всегда разрешимы: dev-fallback, прод-регистрации overrides (TryAdd)
        services.TryAddSingleton<IPermissionEvaluator, AllowAllPermissionEvaluator>();
        services.TryAddSingleton<IBlockInputValidator, AlwaysValidValidator>();
        return services;
    }

    /// <summary>
    /// Порты конвейера §12 с dev-реализациями по умолчанию (no-op):
    /// продакшн-реализации приходят с сервисами (M1) и переопределяют.
    /// </summary>
    public static IServiceCollection AddBlockPipelineDefaults(this IServiceCollection services)
    {
        services.TryAddSingleton<ICheckpointStore, DevNullCheckpointStore>();
        services.TryAddSingleton<IIdempotencyStore, InMemoryIdempotencyStore>();
        services.TryAddSingleton<IEffectJournal, DevNullEffectJournal>();
        services.TryAddSingleton<IAuditSink, DevNullAuditSink>();
        services.TryAddSingleton<IPermissionEvaluator, AllowAllPermissionEvaluator>();
        services.TryAddSingleton<IBlockInputValidator, AlwaysValidValidator>();
        return services;
    }
}
