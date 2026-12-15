namespace FlowForge.Blocks;

/// <summary>
/// §12-3 Audit — аудирует success/failure/denial на любом выходе конвейера.
/// Denial генерируется PermissionMiddleware (§12-4), но аудируется здесь.
/// </summary>
public sealed class AuditMiddleware(IAuditSink audit) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        try
        {
            var result = await next(ctx, ct);
            await audit.AuditAsync(new AuditEntry(
                ctx.TenantId, ctx.RunId, ctx.BlockId, ctx.BlockType,
                result.IsSuccess ? "block.succeeded" : "block.completed",
                ctx.UserId,
                ErrorCode: null,
                At: DateTimeOffset.UtcNow), ct);
            return result;
        }
        catch (BlockPermissionDeniedException denied)
        {
            await audit.AuditAsync(new AuditEntry(
                ctx.TenantId, ctx.RunId, ctx.BlockId, ctx.BlockType,
                "block.denied", ctx.UserId,
                ErrorCode: denied.DeniedBy ?? "PERMISSION_DENIED",
                At: DateTimeOffset.UtcNow), ct);
            throw;
        }
        catch (Exception ex)
        {
            await audit.AuditAsync(new AuditEntry(
                ctx.TenantId, ctx.RunId, ctx.BlockId, ctx.BlockType,
                "block.failed", ctx.UserId,
                ErrorCode: ex.GetType().Name,
                At: DateTimeOffset.UtcNow), ct);
            throw;
        }
    }
}
