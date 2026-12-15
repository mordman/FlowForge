namespace FlowForge.Blocks;

/// <summary>
/// §12-9 EffectJournalOutbox — intent ДО сайд-эффекта, externalId ПОСЛЕ (§9),
/// outbox для downstream-событий. Crash между эффектом и чекпойнтом закрывается
/// reconcile по externalId/idempotencyKey (§18.30).
/// </summary>
public sealed class EffectJournalOutboxMiddleware(IEffectJournal journal) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        var intent = new EffectIntent(
            ctx.RunId, ctx.BlockId, ctx.BlockType, ctx.TenantId,
            ctx.IdempotencyKey ?? $"{ctx.RunId}:{ctx.BlockId}",
            $"side effect of {ctx.BlockType}");

        var intentId = await journal.WriteIntentAsync(intent, ct);
        try
        {
            var result = await next(ctx, ct);
            if (result.ExternalId is { Length: > 0 })
                await journal.CompleteAsync(intentId, result.ExternalId, ct);
            return result;
        }
        catch (Exception ex)
        {
            await journal.FailAsync(intentId, ex.GetType().Name, CancellationToken.None);
            throw;
        }
    }
}
