namespace FlowForge.Blocks;

/// <summary>
/// §12-7 Timeout — total timeout через linked CTS; per-attempt timeout координируется
/// с Resilience (§12-8) — там Polly-таймаут на каждой попытке.
/// </summary>
public sealed class TimeoutMiddleware : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var timeoutMs = ctx.EffectivePolicies.TimeoutMs;
        if (timeoutMs is not > 0)
            return await next(ctx, ct);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeoutMs.Value);
        try
        {
            return await next(ctx, linked.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Telemetry.BlockTimeouts.Add(1, ctx.Tags("timeout"));
            throw new BlockTimeoutException(timeoutMs.Value);
        }
    }
}
