using Microsoft.Extensions.Logging;

namespace FlowForge.Blocks;

/// <summary>
/// §12-1 CorrelationLogging — outermost: correlationId/traceId в лог-скопах,
/// request-level лог жизненного цикла блока (§11.2).
/// </summary>
public sealed class CorrelationLoggingMiddleware(
    ILogger<CorrelationLoggingMiddleware> logger) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        using (logger.BeginScope(new Dictionary<string, object>
               {
                   ["runId"] = ctx.RunId,
                   ["blockId"] = ctx.BlockId,
                   ["blockType"] = ctx.BlockType,
                   ["workflowId"] = ctx.WorkflowId,
                   ["correlationId"] = ctx.CorrelationId,
                   ["tenantId"] = ctx.TenantId,
               }))
        {
            logger.LogInformation("Block {BlockType} {BlockId} started (run {RunId}, attempt {Attempt})",
                ctx.BlockType, ctx.BlockId, ctx.RunId, ctx.Attempt);
            try
            {
                var result = await next(ctx, ct);
                logger.LogInformation("Block {BlockType} {BlockId} completed with outcome {Outcome}",
                    ctx.BlockType, ctx.BlockId, result.Outcome);
                return result;
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Block {BlockType} {BlockId} canceled (run {RunId})",
                    ctx.BlockType, ctx.BlockId, ctx.RunId);
                throw;
            }
            catch (Exception ex)
            {
                // secrets и payload не логируются (§11.1) — только тип и код
                logger.LogError(ex, "Block {BlockType} {BlockId} failed (run {RunId})",
                    ctx.BlockType, ctx.BlockId, ctx.RunId);
                throw;
            }
        }
    }
}
