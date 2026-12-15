namespace FlowForge.Blocks;

/// <summary>
/// §12-10 Checkpoint — persist результата после успешного commit эффекта (§9).
/// Пишется только при checkpoint=true у узла (DSL §1.4).
/// </summary>
public sealed class CheckpointMiddleware(ICheckpointStore store) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var result = await next(ctx, ct);

        if (ctx.Checkpoint && result.IsSuccess)
        {
            await store.SaveAsync(new BlockCheckpoint(
                ctx.RunId, ctx.BlockId, ctx.BlockType, ctx.Attempt,
                ResultRef: $"run:{ctx.RunId}/block:{ctx.BlockId}",
                SavedAt: DateTimeOffset.UtcNow), ct);
        }

        return result;
    }
}
