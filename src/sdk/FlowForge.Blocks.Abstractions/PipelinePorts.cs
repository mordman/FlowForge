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

/// <summary>Журнал эффектов (§9): intent до сайд-эффекта, externalId после.
/// B4-полный (аудит 2026-12-29): журнал стал читаемым outbox'ом — завершение эффекта
/// пишет payload результата, resume читает записи для reconcile прерванных узлов.</summary>
public interface IEffectJournal
{
    Task<string> WriteIntentAsync(EffectIntent intent, CancellationToken ct);
    Task CompleteAsync(string intentId, string externalId, CancellationToken ct);
    Task FailAsync(string intentId, string errorCode, CancellationToken ct);

    /// <summary>Завершение эффекта с payload результата (outbox): выходы узла
    /// восстанавливаются из записи при resume после крэша «эффект есть — состояния нет».
    /// Легаси-реализации без хранилища payload — базовая семантика (без reconcile).</summary>
    Task CompleteWithResultAsync(string intentId, string? externalId, string resultJson, CancellationToken ct)
        => CompleteAsync(intentId, externalId ?? "", ct);

    /// <summary>Записи журнала по run'у (для reconcile при resume). Легаси-реализации — пусто.</summary>
    Task<IReadOnlyList<EffectRecord>> GetByRunAsync(string runId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<EffectRecord>>([]);
}

public sealed record EffectIntent(
    string RunId,
    string BlockId,
    string BlockType,
    string TenantId,
    string IdempotencyKey,
    string Description);

/// <summary>Запись журнала эффектов (B4-полный): результат — сериализованный BlockResult.</summary>
public sealed record EffectRecord(
    string Id,
    string RunId,
    string BlockId,
    string BlockType,
    string IdempotencyKey,
    string Status,             // pending | completed | failed
    string? ExternalId,
    string? ResultJson,
    DateTimeOffset WrittenAt,
    DateTimeOffset? CompletedAt);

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
