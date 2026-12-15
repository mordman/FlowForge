namespace FlowForge.Blocks;

/// <summary>
/// §12-6 IdempotencyCache — проверка idempotencyKey и short-circuit при уже успешном эффекте (§9):
/// succeeded → вернуть сохранённый результат; pending → reconcile (M1); отсутствует → выполниться.
/// Ключ стабилен и не включает attempt.
/// </summary>
public sealed class IdempotencyCacheMiddleware(IIdempotencyStore store) : IBlockMiddleware
{
    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        if (ctx.IdempotencyKey is not { Length: > 0 })
            return await next(ctx, ct);

        var record = await store.GetAsync(ctx.IdempotencyKey, ct);
        if (record is { Status: "succeeded" } and { Result: not null })
            return record.Result; // short-circuit: эффект уже зафиксирован

        if (record is { Status: "pending" })
        {
            // M1: reconcile по externalId/lock и возврат, если эффект уже произошёл.
            // M0: безопасно продолжить — финальная дедупликация на Checkpoint/EffectJournal.
        }

        var result = await next(ctx, ct);
        if (result.IsSuccess)
            await store.SetSucceededAsync(ctx.IdempotencyKey, result, ct);

        return result;
    }
}
