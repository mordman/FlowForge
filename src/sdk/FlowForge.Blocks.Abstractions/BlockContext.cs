using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>
/// Контекст исполнения блока (§5.1 ТЗ). Расширен телеметрическими полями §11.1
/// (workflowId, blockType, attempt, correlation) — их эмитит конвейер §12.
/// Секреты никогда не попадают в контекст как значения: только через <see cref="Credentials"/>.
/// </summary>
public sealed record BlockContext(
    string RunId,
    string BlockId,
    string TenantId,
    Batch Input,
    JsonObject Config,
    VariableScope Vars,
    ICredentialResolver Credentials,
    IBinaryStore Binary,
    IDbProviderFactory Db,
    IHttpClientFactory Http,
    CancellationToken Ct,
    string BlockType = "",
    string BlockVersion = "1.0.0",
    string WorkflowId = "",
    string WorkflowVersion = "1.0.0",
    string UserId = "",
    string CorrelationId = "",
    string Traceparent = "",
    int Attempt = 0,
    BlockPolicies? Policies = null,
    string? IdempotencyKey = null,
    bool Checkpoint = true)
{
    /// <summary>Политики блока с безопасными значениями по умолчанию.</summary>
    public BlockPolicies EffectivePolicies => Policies ?? BlockPolicies.Default;
}

/// <summary>Политики блока, зеркалят $defs/policies DSL (§1.4).</summary>
public sealed record BlockPolicies(
    int? TimeoutMs = null,
    RetryPolicy? RetryOnFail = null,
    CircuitBreakerPolicy? CircuitBreaker = null,
    ThrottlePolicy? Throttle = null,
    BulkheadPolicy? Bulkhead = null)
{
    public static BlockPolicies Default { get; } = new();
}

public sealed record RetryPolicy(
    int Times = 3,
    int IntervalMs = 1000,
    string Backoff = "exponential",
    int JitterMs = 0);

public sealed record CircuitBreakerPolicy(
    int FailureThreshold = 5,
    int SamplingWindowMs = 30_000,
    int BreakMs = 30_000);

public sealed record ThrottlePolicy(int MaxParallel = 1);

public sealed record BulkheadPolicy(int MaxParallel = 1, int QueueSize = 0);
