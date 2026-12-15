namespace FlowForge.Blocks;

/// <summary>
/// §12-4 Permission — RBAC / проект / credential-use: до бизнес-логики.
/// Denial бросает исключение, которое аудируется AuditMiddleware как block.denied.
/// </summary>
public sealed class PermissionMiddleware(IPermissionEvaluator evaluator) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var decision = await evaluator.EvaluateAsync(ctx, ct);
        if (!decision.Allowed)
            throw new BlockPermissionDeniedException(
                $"Block {ctx.BlockType} denied: {decision.Reason}", decision.DeniedBy);

        return await next(ctx, ct);
    }
}
