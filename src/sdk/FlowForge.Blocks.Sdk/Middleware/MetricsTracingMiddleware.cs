using System.Diagnostics;

namespace FlowForge.Blocks;

/// <summary>
/// §12-2 MetricsTracing — outermost метрики/spans (код из ТЗ §12, дословная семантика;
/// tags — allow-list §11.3, без run.id/block.id).
/// </summary>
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
            Telemetry.BlockDuration.Record(sw.Elapsed.TotalSeconds, ctx.Tags());
        }
    }
}
