namespace FlowForge.Blocks;

/// <summary>
/// §12-6 IdempotencyCache — проверка idempotencyKey и short-circuit при уже успешном эффекте (§9):
/// succeeded → вернуть сохранённый результат; ключ свободен → атомарный claim и выполнение.
/// B5 (аудит 2026-12-29): прежний Get → execute → SetSucceeded не был атомарным — два параллельных
/// run с одним ключом оба исполняли эффект. Теперь claim ставится ДО эффекта; проигравший ждёт
/// исхода победителя (до 30 с, опрос 200 мс), затем fail-open (финальная дедупликация — EffectJournal).
/// Ключ стабилен и не включает attempt.
/// </summary>
public sealed class IdempotencyCacheMiddleware(IIdempotencyStore store) : IBlockMiddleware
{
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SettlePoll = TimeSpan.FromMilliseconds(200);

    public async Task<BlockResult> InvokeAsync(BlockContext ctx, BlockDelegate next, CancellationToken ct)
    {
        if (ctx.IdempotencyKey is not { Length: > 0 })
            return await next(ctx, ct);

        var record = await store.GetAsync(ctx.IdempotencyKey, ct);
        if (record is { Status: "succeeded" } and { Result: not null })
            return record.Result; // short-circuit: эффект уже зафиксирован

        if (!await store.TryClaimAsync(ctx.IdempotencyKey, ct))
        {
            // ключ занят другим исполнителем — ждём его исхода, не повторяя эффект
            var settled = await WaitSettledAsync(ctx.IdempotencyKey, ct);
            if (settled is { Status: "succeeded" } and { Result: not null })
                return settled.Result;
            // ожидание исчерпано или эффект не удался — исполняем сами (fail-open, дедуп на журнале)
        }

        var result = await next(ctx, ct);
        if (result.IsSuccess)
            await store.SetSucceededAsync(ctx.IdempotencyKey, result, ct);

        return result;
    }

    private async Task<IdempotencyRecord?> WaitSettledAsync(string key, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + SettleTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(SettlePoll, ct);
            if (await store.GetAsync(key, ct) is { Status: "succeeded" } settled)
                return settled;
        }
        return null;
    }
}
