using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FlowForge.Sdk;

/// <summary>
/// Конвейер исполнения блока (§12): 10 middleware в явном порядке — внешние слои первыми.
/// Порядок регистрируется/тестируется (BlockPipelineDescriptor) — архитектурный тест §16.
/// </summary>
public sealed class BlockPipelineBuilder
{
    private readonly List<IBlockMiddleware> _middlewares = [];

    public BlockPipelineBuilder Use<TMiddleware>() where TMiddleware : IBlockMiddleware, new()
        => Use(new TMiddleware());

    public BlockPipelineBuilder Use(IBlockMiddleware middleware)
    {
        _middlewares.Add(middleware);
        return this;
    }

    /// <summary>Собирает конвейер вокруг блока: первый слой списка — самый внешний.</summary>
    public BlockDelegate Build(IBlock block)
    {
        BlockDelegate terminal = (ctx, ct) => block.ExecuteAsync(ctx, ct);
        for (var i = _middlewares.Count - 1; i >= 0; i--)
        {
            var middleware = _middlewares[i];
            var next = terminal;
            terminal = (ctx, ct) => middleware.InvokeAsync(ctx, next, ct);
        }
        return terminal;
    }

    /// <summary>Имена слоёв в порядке исполнения — для архитектурного теста «pipeline order».</summary>
    public IReadOnlyList<string> MiddlewareOrder =>
        _middlewares.Select(m => m.GetType().Name).ToArray();
}

/// <summary>Зафиксированный порядок конвейера — для теста «pipeline order» (§16).</summary>
public sealed record BlockPipelineDescriptor(IReadOnlyList<string> MiddlewareOrder);

// ── 10 middleware (§12), канонический порядок ────────────────────────────────

/// <summary>1 (outermost): correlationId/traceId, лог-скоупы уровня исполнения.</summary>
public sealed class CorrelationLoggingMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): Activity.Baggage + ILogger.BeginScope(RunId, BlockId, TenantId, CorrelationId).
        return next(ctx, ct);
    }
}

/// <summary>2 (outermost): метрики и спаны — из бизнес-кода блоков телеметрия исключена.</summary>
public sealed class MetricsTracingMiddleware : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        using var activity = Telemetry.Blocks.StartActivity($"block {ctx.BlockType}");
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await next(ctx, ct);
            Telemetry.BlockExecutions.Add(1, ctx.Tags(result.Outcome));
            return result;
        }
        catch (Exception ex)
        {
            Telemetry.BlockErrors.Add(1, ctx.Tags("failed", ex.GetType().Name));
            throw;
        }
        finally
        {
            Telemetry.BlockDuration.Record(sw.Elapsed.TotalSeconds, ctx.Tags("ok"));
        }
    }
}

/// <summary>3: аудит успеха/ошибки/denial на любом исходе.</summary>
public sealed class AuditMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): запись в audit_events (append-only, hash-chain) — успех/ошибка/отказ.
        return next(ctx, ct);
    }
}

/// <summary>4: RBAC/проект/credential-use — проверка права на операцию.</summary>
public sealed class PermissionMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): проверка RBAC + права на использование учётной записи (credential-use).
        return next(ctx, ct);
    }
}

/// <summary>5: JSON Schema входов/конфига блока.</summary>
public sealed class ValidationMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): валидация Config против Schema (JsonSchema) + ошибки => VALIDATION_ERROR.
        return next(ctx, ct);
    }
}

/// <summary>6: идемпотентность — короткое замыкание при уже успешном эффекте.</summary>
public sealed class IdempotencyCacheMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): idempotency_keys (pending|succeeded|failed) — при succeeded вернуть сохранённый результат.
        return next(ctx, ct);
    }
}

/// <summary>7: общий timeout через linked CTS; per-attempt координируется с Resilience.</summary>
public sealed class TimeoutMiddleware : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // Политики приходят в ctx.Config (§1.4); координация per-attempt — в ResilienceMiddleware.
        var timeoutMs = ctx.Config["policies"]?["timeoutMs"]?.GetValue<int>() ?? 0;
        if (timeoutMs <= 0)
        {
            return await next(ctx, ct);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeoutMs);
        try
        {
            return await next(ctx, linked.Token);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            Telemetry.BlockTimeouts.Add(1, ctx.Tags("timeout"));
            throw new TimeoutException(
                $"Блок {ctx.BlockType} превысил таймаут {timeoutMs} мс (run {ctx.RunId}).");
        }
    }
}

/// <summary>8: Polly — retry / circuit breaker / throttle / bulkhead; per-attempt метрики.</summary>
public sealed class ResilienceMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): Polly v8 — retryOnFail, circuitBreaker, throttle, bulkhead из ctx.Config["policies"].
        return next(ctx, ct);
    }
}

/// <summary>9: EffectJournal — intent до сайд-эффекта, externalId после, outbox для downstream.</summary>
public sealed class EffectJournalOutboxMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): journal(intent) → next → journal(externalId); outbox-события для Orchestrator.
        return next(ctx, ct);
    }
}

/// <summary>10: чекпойнт результата после успешного commit эффекта (§9: ADR-0004).</summary>
public sealed class CheckpointMiddleware : IBlockMiddleware
{
    public Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        // TODO(M1): чекпойнт (runId, blockId, batch) — только после успешного commit эффекта.
        return next(ctx, ct);
    }
}

// ── Регистрация в DI ──────────────────────────────────────────────────────

public static class ServiceCollectionExtensions
{
    /// <summary>Регистрация блока в каталоге (пример §5.2: services.AddBlock&lt;InnValidatorBlock&gt;();).</summary>
    public static IServiceCollection AddBlock<TBlock>(this IServiceCollection services)
        where TBlock : class, IBlock, new()
    {
        services.AddTransient<TBlock>();
        TBlock probe = new();
        services.AddSingleton(new BlockRegistration(probe.TypeId, probe.Version, typeof(TBlock)));
        return services;
    }

    /// <summary>Конвейер 10 middleware в каноническом порядке §12 (AddDefaultBlockPipeline).</summary>
    public static IServiceCollection AddDefaultBlockPipeline(this IServiceCollection services)
        => services.AddBlockPipeline(p => p
            .Use<CorrelationLoggingMiddleware>()
            .Use<MetricsTracingMiddleware>()
            .Use<AuditMiddleware>()
            .Use<PermissionMiddleware>()
            .Use<ValidationMiddleware>()
            .Use<IdempotencyCacheMiddleware>()
            .Use<TimeoutMiddleware>()
            .Use<ResilienceMiddleware>()
            .Use<EffectJournalOutboxMiddleware>()
            .Use<CheckpointMiddleware>());

    /// <summary>Регистрация конвейера с явной конфигурацией порядка.</summary>
    public static IServiceCollection AddBlockPipeline(
        this IServiceCollection services,
        Action<BlockPipelineBuilder> configure)
    {
        var builder = new BlockPipelineBuilder();
        configure(builder);
        services.AddSingleton(new BlockPipelineDescriptor(builder.MiddlewareOrder));
        return services;
    }
}
