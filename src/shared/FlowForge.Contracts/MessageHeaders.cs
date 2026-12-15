namespace FlowForge.Contracts;

/// <summary>
/// Заголовки сообщений шины (§9 Outbox/Inbox ТЗ): messageId, correlationId, traceparent,
/// tracestate, idempotencyKey, tenantId, workflowId, runId, blockId, schemaVersion.
/// </summary>
public static class MessageHeaders
{
    public const string MessageId = "messageId";
    public const string CorrelationId = "correlationId";
    public const string Traceparent = "traceparent";
    public const string Tracestate = "tracestate";
    public const string IdempotencyKey = "idempotencyKey";
    public const string TenantId = "tenantId";
    public const string WorkflowId = "workflowId";
    public const string RunId = "runId";
    public const string BlockId = "blockId";
    public const string SchemaVersion = "schemaVersion";

    /// <summary>Обязательный набор для каждого сообщения платформы.</summary>
    public static readonly string[] Required =
    [
        MessageId, CorrelationId, Traceparent, TenantId, WorkflowId, RunId, BlockId, SchemaVersion,
    ];
}

/// <summary>Телеметрические атрибуты (§11.1): обязательный минимум на каждый log/span/metric.</summary>
public static class TelemetryAttributes
{
    public const string Service = "service.name";
    public const string ServiceVersion = "service.version";
    public const string Environment = "deployment.environment";
    public const string Tenant = "tenant.id";
    public const string Workflow = "workflow.id";
    public const string WorkflowVersion = "workflow.version";
    public const string Run = "run.id";
    public const string Block = "block.id";
    public const string BlockType = "block.type";
    public const string Attempt = "attempt";
    public const string User = "user.id";
    public const string Agent = "agent.id";
}
