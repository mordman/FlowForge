using System.Collections.Concurrent;

namespace FlowForge.Blocks;

/// <summary>
/// Dev-реализации портов конвейера §12 (переопределяются сервисами в M1).
/// Помечены [M1] там, где продакшн-реализация обязательна к гейту M1.
/// </summary>

[Obsolete("Dev-only; заменяется PG-реализацией в M1 (Orchestrator)")]
public sealed class DevNullCheckpointStore : ICheckpointStore
{
    public Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct) => Task.CompletedTask;
}

[Obsolete("Dev-only; заменяется PG-реализацией в M1 (Orchestrator)")]
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentDictionary<string, IdempotencyRecord> _store = new();

    public Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct)
        => Task.FromResult(_store.GetValueOrDefault(key));

    public Task SetPendingAsync(string key, CancellationToken ct)
    {
        _store[key] = new IdempotencyRecord(key, "pending", null, null, DateTimeOffset.UtcNow, null);
        return Task.CompletedTask;
    }

    public Task SetSucceededAsync(string key, BlockResult result, CancellationToken ct)
    {
        _store[key] = new IdempotencyRecord(key, "succeeded", result, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(24));
        return Task.CompletedTask;
    }

    /// <summary>B5 (аудит 2026-12-29): атомарный claim — TryAdd: второй параллельный run
    /// с тем же ключом не проходит и не исполняет эффект повторно.</summary>
    public Task<bool> TryClaimAsync(string key, CancellationToken ct)
        => Task.FromResult(_store.TryAdd(key,
            new IdempotencyRecord(key, "pending", null, null, DateTimeOffset.UtcNow, null)));
}

[Obsolete("Dev-only; заменяется PG-реализацией в M1")]
public sealed class DevNullEffectJournal : IEffectJournal
{
    public Task<string> WriteIntentAsync(EffectIntent intent, CancellationToken ct)
        => Task.FromResult(Guid.NewGuid().ToString("N"));

    public Task CompleteAsync(string intentId, string externalId, CancellationToken ct)
        => Task.CompletedTask;

    public Task FailAsync(string intentId, string errorCode, CancellationToken ct)
        => Task.CompletedTask;
}

[Obsolete("Dev-only; заменяется Audit/History в M1 (append-only, hash-chain §11.7)")]
public sealed class DevNullAuditSink : IAuditSink
{
    public Task AuditAsync(AuditEntry entry, CancellationToken ct) => Task.CompletedTask;
}

[Obsolete("Dev-only; RBAC Identity подключается в M1 (§13)")]
public sealed class AllowAllPermissionEvaluator : IPermissionEvaluator
{
    public Task<PermissionDecision> EvaluateAsync(BlockContext ctx, CancellationToken ct)
        => Task.FromResult(new PermissionDecision(true));
}

[Obsolete("Dev-only; JsonSchema.Net-валидатор подключается в M1 (§12-5)")]
public sealed class AlwaysValidValidator : IBlockInputValidator
{
    public Task<ValidationOutcome> ValidateAsync(BlockContext ctx, CancellationToken ct)
        => Task.FromResult(new ValidationOutcome(true, []));
}
