using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.GraphEngine;

/// <summary>Статус Run (§8): running/succeeded/failed/cancelled/paused + waiting.</summary>
public enum RunStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    Paused,
}

public enum NodeStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Skipped,
}

/// <summary>Буфер входа узла: партия с ребра или маркер окончания ветви (для activation=all).</summary>
public sealed record NodeBuffer(
    string FromNode,
    string FromPort,
    string Kind,                     // data | control | skipped
    IReadOnlyList<JsonObject> Items);

public sealed record NodeRunState(
    string NodeId,
    NodeStatus Status,
    int Attempt,
    Dictionary<string, List<JsonObject>> Outputs,   // порт → items (json)
    IReadOnlyList<string> BinaryRefs,
    string? Error,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt)
{
    public static NodeRunState PendingState(string nodeId) =>
        new(nodeId, NodeStatus.Pending, 0, [], [], null, null, null);
}

public sealed record RunEvent(DateTimeOffset At, string Type, string? NodeId, string Message);

/// <summary>Durable-состояние Run (§8-9): только ссылки/JSON — байты в BinaryStore.</summary>
public sealed class RunState
{
    public string RunId { get; init; } = "run-" + Guid.NewGuid().ToString("N")[..12];
    public string WorkflowId { get; init; } = "";
    public string WorkflowVersion { get; init; } = "1.0.0";
    public string WorkflowName { get; init; } = "";
    public string TenantId { get; init; } = "default";
    public string UserId { get; init; } = "";
    public string? CorrelationId { get; init; }
    public RunStatus Status { get; set; } = RunStatus.Pending;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Error { get; set; }

    /// <summary>Узел, ожидающий внешнего события (§4.16): WaitEvent/ApprovalRequest в паузе.</summary>
    public string? WaitingNode { get; set; }

    /// <summary>Ключ ожидаемого события (для валидации вебхука возобновления).</summary>
    public string? WaitingEventKey { get; set; }

    public Dictionary<string, object?> Params { get; init; } = [];
    public Dictionary<string, NodeRunState> NodeStates { get; init; } = [];
    public Dictionary<string, List<NodeBuffer>> Buffers { get; init; } = [];
    public List<RunEvent> Events { get; } = [];

    public void Log(string type, string? nodeId, string message)
    {
        lock (Events)
        {
            Events.Add(new RunEvent(DateTimeOffset.UtcNow, type, nodeId, message));
            if (Events.Count > 500)
                Events.RemoveAt(0);
        }
    }

    public void SetNode(string nodeId, NodeRunState state)
    {
        lock (NodeStates)
        {
            NodeStates[nodeId] = state;
        }
    }

    public NodeRunState Node(string nodeId)
    {
        lock (NodeStates)
        {
            return NodeStates.TryGetValue(nodeId, out var state) ? state : NodeRunState.PendingState(nodeId);
        }
    }
}

/// <summary>Поручения запуска (§14: POST /runs): параметры, payload триггера, correlation.</summary>
public sealed record RunOptions(
    string? RunId = null,
    string TenantId = "default",
    string UserId = "",
    string? CorrelationId = null,
    IReadOnlyDictionary<string, object?>? Params = null,
    JsonObject? Trigger = null,
    IReadOnlyList<Item>? InitialItems = null,
    string? Environment = null)
{
    public static RunOptions Default { get; } = new();
}
