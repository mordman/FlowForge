using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace FlowForge.Blocks;

/// <summary>
/// §12-8 Resilience — Polly v8: retry / circuit breaker / throttle / bulkhead;
/// per-attempt логирование/метрики/spans создаются внутри (§12 ТЗ).
/// </summary>
public sealed class ResilienceMiddleware(
    ILogger<ResilienceMiddleware> logger) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var p = ctx.EffectivePolicies;
        var pipeline = BuildPipeline(p, ctx, logger);

        try
        {
            // Polly v8: колбэк возвращает ValueTask<T>; параметр типизирован явно,
            // чтобы не выбиралась перегрузка с ResilienceContext (CS1503)
            return await pipeline.ExecuteAsync(
                (CancellationToken token) => new ValueTask<BlockResult>(next(ctx, token)),
                ct);
        }
        catch (OperationCanceledException)
        {
            // отмена/таймаут проходит наружу как есть: TimeoutMiddleware (§12-7, внешний слой)
            // отличает linked-CTS таймаут от пользовательской отмены и бросает BlockTimeoutException
            throw;
        }
        catch (Exception ex)
        {
            // блок упал ПОСЛЕ исчерпания политик — уходит в onError-семантику Run (§1.4)
            var attempts = (p.RetryOnFail?.Times ?? 0) + 1;
            throw new BlockExecutionException(ctx.BlockType, attempts, ex);
        }
    }

    private static ResiliencePipeline<BlockResult> BuildPipeline(
        BlockPolicies p, BlockContext ctx, ILogger<ResilienceMiddleware> logger)
    {
        var builder = new ResiliencePipelineBuilder<BlockResult>();

        if (p.RetryOnFail is { } retry)
        {
            builder.AddRetry(new RetryStrategyOptions<BlockResult>
            {
                MaxRetryAttempts = retry.Times,
                Delay = TimeSpan.FromMilliseconds(Math.Max(retry.IntervalMs, 1)),
                BackoffType = retry.Backoff switch
                {
                    "fixed" => DelayBackoffType.Constant,
                    "linear" => DelayBackoffType.Linear,
                    _ => DelayBackoffType.Exponential,
                },
                UseJitter = retry.JitterMs > 0,
                OnRetry = args =>
                {
                    Telemetry.BlockRetries.Add(1,
                        ctx.Tags("retry", args.AttemptNumber));
                    logger.LogWarning(
                        "Block {BlockType} retry {Attempt} after {Delay}ms (run {RunId})",
                        ctx.BlockType, args.AttemptNumber + 1,
                        args.RetryDelay.TotalMilliseconds, ctx.RunId);
                    return ValueTask.CompletedTask;
                },
            });
        }

        if (p.CircuitBreaker is { } cb)
        {
            builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<BlockResult>
            {
                FailureRatio = 0.5,
                MinimumThroughput = cb.FailureThreshold,
                SamplingDuration = TimeSpan.FromMilliseconds(cb.SamplingWindowMs),
                BreakDuration = TimeSpan.FromMilliseconds(cb.BreakMs),
            });
        }

        // throttle и bulkhead — оба лимитируют параллелизм (§1.4): bulkhead с очередью,
        // throttle — жёсткое ограничение maxParallel.
        if (p.Bulkhead is { } bulkhead)
        {
            builder.AddConcurrencyLimiter(
                permitLimit: bulkhead.MaxParallel,
                queueLimit: Math.Max(bulkhead.QueueSize, 0));
        }
        else if (p.Throttle is { } throttle)
        {
            builder.AddConcurrencyLimiter(
                permitLimit: throttle.MaxParallel,
                queueLimit: 0);
        }

        return builder.Build();
    }
}
