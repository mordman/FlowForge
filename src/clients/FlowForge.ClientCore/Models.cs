// DTO сервера (Gateway /api/v1) — контракты REST M6.0+ (совпадают с клиентом web).
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlowForge.ClientCore;

public sealed record BlockDescriptor(
    [property: JsonPropertyName("typeId")] string TypeId,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("displayName")] string? DisplayName,
    [property: JsonPropertyName("schema")] BlockSchemaDto? Schema);

public sealed record BlockSchemaDto(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("properties")] Dictionary<string, BlockPropertyDto>? Properties);

public sealed record BlockPropertyDto(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("format")] string? Format,
    [property: JsonPropertyName("default")] JsonElement? Default,
    [property: JsonPropertyName("enum")] List<string>? EnumValues);

public sealed record WorkflowListItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version);

public sealed class WorkflowDsl
{
    [JsonPropertyName("schemaVersion")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("metadata")] public WorkflowMetadata Metadata { get; set; } = new();
    [JsonPropertyName("graph")] public WorkflowGraph Graph { get; set; } = new();
    [JsonPropertyName("layout")] public WorkflowLayout? Layout { get; set; }

    // B11 (аудит 2026-12-29): корневые секции DSL — raw-JSON-сквозной перенос редактором
    [JsonPropertyName("params")] public JsonElement? Params { get; set; }
    [JsonPropertyName("vars")] public JsonElement? Vars { get; set; }
    [JsonPropertyName("settings")] public JsonElement? Settings { get; set; }
    [JsonPropertyName("environments")] public JsonElement? Environments { get; set; }
    [JsonPropertyName("eventHandlers")] public JsonElement? EventHandlers { get; set; }
}

public sealed class WorkflowMetadata
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("version")] public string Version { get; set; } = "1.0.0";
}

public sealed class WorkflowGraph
{
    [JsonPropertyName("nodes")] public List<DslNode> Nodes { get; set; } = [];
    [JsonPropertyName("edges")] public List<DslEdge> Edges { get; set; } = [];

    // B11: группы исполнения §5.2 — raw-JSON-сквозной перенос
    [JsonPropertyName("groups")] public JsonElement? Groups { get; set; }
}

public sealed class WorkflowLayout
{
    [JsonPropertyName("visualGroups")] public List<VisualGroup> VisualGroups { get; set; } = [];
}

public sealed class DslNode
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("x")] public double? X { get; set; }
    [JsonPropertyName("y")] public double? Y { get; set; }
    [JsonPropertyName("config")] public Dictionary<string, object?>? Config { get; set; }
    [JsonPropertyName("itemMode")] public string? ItemMode { get; set; }
    [JsonPropertyName("onError")] public string? OnError { get; set; }
    [JsonPropertyName("activation")] public string? Activation { get; set; }
    [JsonPropertyName("missingBranchPolicy")] public string? MissingBranchPolicy { get; set; }
    [JsonPropertyName("executeOnce")] public bool? ExecuteOnce { get; set; }
    [JsonPropertyName("checkpoint")] public bool? Checkpoint { get; set; }
    [JsonPropertyName("idempotencyKey")] public string? IdempotencyKey { get; set; }
    [JsonPropertyName("group")] public string? Group { get; set; }
    [JsonPropertyName("notes")] public string? Notes { get; set; }

    /// <summary>B11: node-политики — raw-JSON, сквозной перенос редактором.</summary>
    [JsonPropertyName("policies")] public JsonElement? Policies { get; set; }
}

public sealed class DslEdge
{
    [JsonPropertyName("from")] public string From { get; set; } = "";
    [JsonPropertyName("to")] public string To { get; set; } = "";
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("condition")] public string? Condition { get; set; }

    /// <summary>B11: выражение при condition=expression (движок читает/пишет expr).</summary>
    [JsonPropertyName("expr")] public string? Expr { get; set; }
}

public sealed class VisualGroup
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("color")] public string? Color { get; set; }
    [JsonPropertyName("collapsed")] public bool? Collapsed { get; set; }
    [JsonPropertyName("children")] public List<string> Children { get; set; } = [];
}

public sealed record RunSummary(
    [property: JsonPropertyName("runId")] string RunId,
    [property: JsonPropertyName("workflowId")] string WorkflowId,
    [property: JsonPropertyName("workflowName")] string WorkflowName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("startedAt")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("finishedAt")] DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("nodesTotal")] int NodesTotal,
    [property: JsonPropertyName("nodesSucceeded")] int NodesSucceeded,
    [property: JsonPropertyName("nodesFailed")] int NodesFailed);

public sealed class RunsPage
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("page")] public int Page { get; set; }
    [JsonPropertyName("pageSize")] public int PageSize { get; set; }
    [JsonPropertyName("items")] public List<RunSummary> Items { get; set; } = [];
}

public sealed class RunResponse
{
    [JsonPropertyName("runId")] public string RunId { get; set; } = "";
    [JsonPropertyName("workflowId")] public string WorkflowId { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("nodes")] public List<NodeResponse> Nodes { get; set; } = [];
    [JsonPropertyName("events")] public List<EventResponse> Events { get; set; } = [];
}

public sealed class NodeResponse
{
    [JsonPropertyName("nodeId")] public string NodeId { get; set; } = "";
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("attempt")] public int Attempt { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("ports")] public Dictionary<string, int>? Ports { get; set; }
}

public sealed class EventResponse
{
    [JsonPropertyName("at")] public DateTimeOffset At { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("nodeId")] public string? NodeId { get; set; }
    [JsonPropertyName("message")] public string Message { get; set; } = "";
}

public sealed record CredentialDescriptor(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("updatedAt")] string? UpdatedAt);

public sealed record WebhookRouteDto(
    [property: JsonPropertyName("route")] string Route,
    [property: JsonPropertyName("workflowId")] string WorkflowId,
    [property: JsonPropertyName("nodeId")] string NodeId,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("responseMode")] string ResponseMode);

public sealed class ExpressionEvaluateResponse
{
    [JsonPropertyName("result")] public JsonElement? Result { get; set; }
}

public sealed class RunEventSignalr
{
    [JsonPropertyName("runId")] public string RunId { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("nodeId")] public string? NodeId { get; set; }
    [JsonPropertyName("message")] public string Message { get; set; } = "";
    [JsonPropertyName("at")] public DateTimeOffset At { get; set; }
}
