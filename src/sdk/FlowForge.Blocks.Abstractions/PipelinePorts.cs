namespace FlowForge.Blocks;

/// <summary>
/// Порты внешних зависимостей конвейера §12. Реализации по умолчанию (no-op/dev) живут в Sdk;
/// продакшн-реализации подключают сервисы в M1–M2. Блоки через порты не выходят за песочницу.
/// </summary>

/// <summary>Запись чекпойнта Run после успешного commit эффекта (§9, §12-10).</summary>
public interface ICheckpointStore
{
    Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct);
}

public sealed record BlockCheckpoint(
    string RunId,
    string BlockId,
    string BlockType,
    int Attempt,
    string ResultRef,
    DateTimeOffset SavedAt);

/// <summary>Хранилище идемпотентности (§9): ключ стабилен, не включает attempt.</summary>
public interface IIdempotencyStore
{
    Task<IdempotencyRecord?> GetAsync(string key, CancellationToken ct);

    Task SetPendingAsync(string key, CancellationToken ct);

    Task SetSucceededAsync(string key, BlockResult result, CancellationToken ct);

    /// <summary>B5 (аудит 2026-12-29): атомарный claim — «INSERT, если ключ свободен».
    /// false — ключ уже занят (pending другого исполнителя либо succeeded). Реализации без
    /// атомарности (фейки) могут оставить базовую семантику — всегда true (поведение до фикса).</summary>
    Task<bool> TryClaimAsync(string key, CancellationToken ct) => Task.FromResult(true);
}

public sealed record IdempotencyRecord(
    string Key,
    string Status,             // pending | succeeded | failed
    BlockResult? Result,
    string? ExternalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>Журнал эффектов (§9): intent до сайд-эффекта, externalId после.</summary>
public interface IEffectJournal
{
    Task<string> WriteIntentAsync(EffectIntent intent, CancellationToken ct);
    Task CompleteAsync(string intentId, string externalId, CancellationToken ct);
    Task FailAsync(string intentId, string errorCode, CancellationToken ct);
}

public sealed record EffectIntent(
    string RunId,
    string BlockId,
    string BlockType,
    string TenantId,
    string IdempotencyKey,
    string Description);

/// <summary>Неизменяемый аудит-след (§11.7): аудируются success/failure/denial любого выхода.</summary>
public interface IAuditSink
{
    Task AuditAsync(AuditEntry entry, CancellationToken ct);
}

public sealed record AuditEntry(
    string TenantId,
    string RunId,
    string BlockId,
    string BlockType,
    string Action,             // block.succeeded | block.failed | block.denied | …
    string Actor,
    string? ErrorCode,
    DateTimeOffset At);

/// <summary>RBAC/проект/credential-use (§13) — вычисляется ДО бизнес-логики.</summary>
public interface IPermissionEvaluator
{
    Task<PermissionDecision> EvaluateAsync(BlockContext ctx, CancellationToken ct);
}

public sealed record PermissionDecision(bool Allowed, string? Reason = null, string? DeniedBy = null);

/// <summary>Валидация входов/конфига блока по JSON Schema (§12-5).</summary>
public interface IBlockInputValidator
{
    Task<ValidationOutcome> ValidateAsync(BlockContext ctx, CancellationToken ct);
}

public sealed record ValidationOutcome(bool Valid, IReadOnlyList<string> Errors);
