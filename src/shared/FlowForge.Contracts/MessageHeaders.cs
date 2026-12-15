namespace FlowForge.Contracts;

/// <summary>
/// Заголовки сообщений (§9): обязательные на любом транспорте — RabbitMQ (Wolverine), HTTP, gRPC.
/// Сквозной traceId до DeviceAgent подтверждается автотестом (§18.11).
/// </summary>
public static class MessageHeaders
{
    public const string MessageId = "x-ff-message-id";
    public const string CorrelationId = "x-ff-correlation-id";
    public const string Traceparent = "traceparent"; // W3C
    public const string Tracestate = "tracestate";
    public const string IdempotencyKey = "x-ff-idempotency-key";
    public const string TenantId = "x-ff-tenant-id";
    public const string WorkflowId = "x-ff-workflow-id";
    public const string RunId = "x-ff-run-id";
    public const string BlockId = "x-ff-block-id";
    public const string SchemaVersion = "x-ff-schema-version";
}

/// <summary>События SignalR /hubs/runs и /hubs/chat (§14).</summary>
public static class RunEventNames
{
    public const string RunStarted = "run.started";
    public const string BlockStarted = "block.started";
    public const string BlockCompleted = "block.completed";
    public const string RunFailed = "run.failed";
    public const string RunWaiting = "run.waiting";
    public const string ChatToken = "chat.token";
}
