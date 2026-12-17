using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.GraphEngine;

namespace FlowForge.Persistence;

/// <summary>RunState (§8-9) ↔ реляционные строки: runs + block_results + run_events (+ буферы JSON).</summary>
public static class RunStateMapper
{
    public static async Task SaveAsync(FlowForgeDbContext db, RunState state, CancellationToken ct = default)
    {
        var entity = await db.Runs.FindAsync([state.RunId], ct);
        if (entity is null)
        {
            entity = new RunEntity { Id = state.RunId };
            db.Runs.Add(entity);
        }

        entity.TenantId = state.TenantId;
        entity.WorkflowId = state.WorkflowId;
        entity.WorkflowVersion = state.WorkflowVersion;
        entity.WorkflowName = state.WorkflowName;
        entity.UserId = state.UserId;
        entity.CorrelationId = state.CorrelationId;
        entity.Status = state.Status.ToString();
        entity.Error = state.Error;
        entity.WaitingNode = state.WaitingNode;
        entity.WaitingEventKey = state.WaitingEventKey;
        entity.ParamsJson = ToJson(ParamsToJson(state));
        entity.BuffersJson = ToJson(BuffersToJson(state));
        entity.StartedAt = state.StartedAt.UtcDateTime;
        entity.FinishedAt = state.FinishedAt?.UtcDateTime;

        var existingResults = db.BlockResults.Where(x => x.RunId == state.RunId);
        db.BlockResults.RemoveRange(existingResults);
        foreach (var (nodeId, node) in state.NodeStates)
        {
            db.BlockResults.Add(new BlockResultEntity
            {
                RunId = state.RunId,
                NodeId = nodeId,
                TenantId = state.TenantId,
                Status = node.Status.ToString(),
                Attempt = node.Attempt,
                OutputsJson = ToJson(OutputsToJson(node)),
                BinaryRefsJson = ToJson(new JsonArray([.. node.BinaryRefs.Select(b => JsonValue.Create(b))])),
                Error = node.Error,
                StartedAt = node.StartedAt?.UtcDateTime,
                FinishedAt = node.FinishedAt?.UtcDateTime,
            });
        }

        var existingEvents = db.RunEvents.Where(x => x.RunId == state.RunId);
        db.RunEvents.RemoveRange(existingEvents);
        foreach (var ev in state.Events)
        {
            db.RunEvents.Add(new RunEventEntity
            {
                RunId = state.RunId,
                TenantId = state.TenantId,
                At = ev.At.UtcDateTime,
                Type = ev.Type,
                NodeId = ev.NodeId,
                Message = ev.Message,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public static async Task<RunState?> LoadAsync(FlowForgeDbContext db, string runId, CancellationToken ct = default)
    {
        var entity = await db.Runs.FindAsync([runId], ct);
        if (entity is null)
            return null;

        var state = new RunState
        {
            RunId = entity.Id,
            WorkflowId = entity.WorkflowId,
            WorkflowVersion = entity.WorkflowVersion,
            WorkflowName = entity.WorkflowName,
            TenantId = entity.TenantId,
            UserId = entity.UserId,
            CorrelationId = entity.CorrelationId,
            Status = Enum.Parse<RunStatus>(entity.Status),
            Error = entity.Error,
            WaitingNode = entity.WaitingNode,
            WaitingEventKey = entity.WaitingEventKey,
            StartedAt = new DateTimeOffset(entity.StartedAt, TimeSpan.Zero),
            FinishedAt = entity.FinishedAt is { } fin ? new DateTimeOffset(fin, TimeSpan.Zero) : null,
        };
        foreach (var (name, value) in JsonToClr(JsonToNode(entity.ParamsJson).AsObject()))
            state.Params[name] = value;

        foreach (var result in db.BlockResults.Where(x => x.RunId == runId))
        {
            var outputs = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
            foreach (var (port, items) in JsonToNode(result.OutputsJson).AsObject())
                outputs[port] = [.. items!.AsArray().Select(i => (JsonObject)i!.DeepClone())];
            state.SetNode(result.NodeId, new NodeRunState(
                result.NodeId,
                Enum.Parse<NodeStatus>(result.Status),
                result.Attempt,
                outputs,
                [.. JsonToNode(result.BinaryRefsJson).AsArray().Select(r => (string)r!)],
                result.Error,
                result.StartedAt is { } s ? new DateTimeOffset(s, TimeSpan.Zero) : null,
                result.FinishedAt is { } f ? new DateTimeOffset(f, TimeSpan.Zero) : null));
        }

        foreach (var ev in db.RunEvents.Where(x => x.RunId == runId).OrderBy(x => x.Id))
            state.Events.Add(new RunEvent(
                new DateTimeOffset(ev.At, TimeSpan.Zero), ev.Type, ev.NodeId, ev.Message));

        foreach (var (nodeId, buffers) in BuffersFromJson(JsonToNode(entity.BuffersJson).AsObject()))
            state.Buffers[nodeId] = [.. buffers];

        return state;
    }

    private static JsonObject ParamsToJson(RunState state)
    {
        var json = new JsonObject();
        foreach (var (name, value) in state.Params)
            json[name] = value is null ? null : System.Text.Json.JsonSerializer.SerializeToNode(value);
        return json;
    }

    private static JsonObject OutputsToJson(NodeRunState node)
    {
        var json = new JsonObject();
        foreach (var (port, items) in node.Outputs)
            json[port] = new JsonArray([.. items.Select(i => i.DeepClone())]);
        return json;
    }

    private static JsonObject BuffersToJson(RunState state)
    {
        var json = new JsonObject();
        foreach (var (nodeId, buffers) in state.Buffers)
        {
            var arr = new JsonArray();
            foreach (var buffer in buffers)
            {
                arr.Add(new JsonObject
                {
                    ["from"] = buffer.FromNode,
                    ["port"] = buffer.FromPort,
                    ["kind"] = buffer.Kind,
                    ["items"] = new JsonArray([.. buffer.Items.Select(i => i.DeepClone())]),
                });
            }

            json[nodeId] = arr;
        }

        return json;
    }

    private static IEnumerable<KeyValuePair<string, List<NodeBuffer>>> BuffersFromJson(JsonObject json)
    {
        foreach (var (nodeId, arr) in json)
        {
            var buffers = new List<NodeBuffer>();
            foreach (var raw in arr!.AsArray())
            {
                var obj = raw!.AsObject();
                buffers.Add(new NodeBuffer(
                    (string)obj["from"]!,
                    (string)obj["port"]!,
                    (string)obj["kind"]!,
                    [.. obj["items"]!.AsArray().Select(i => (JsonObject)i!.DeepClone())]));
            }

            yield return new KeyValuePair<string, List<NodeBuffer>>(nodeId, buffers);
        }
    }

    /// <summary>JsonElement-путь: детерминированное приведение к CLR-примитивам
    /// (JsonValue.TryGetValue&lt;T&gt; на element-backed значениях зависит от хоста).</summary>
    private static Dictionary<string, object?> JsonToClr(JsonObject json)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json.ToJsonString());
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            result[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number when prop.Value.TryGetInt64(out var l) => l,
                JsonValueKind.Number => prop.Value.GetDouble(),
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Null => null,
                _ => JsonNode.Parse(prop.Value.GetRawText())!.DeepClone(),
            };
        }

        return result;
    }

    private static JsonNode JsonToNode(string json)
        => JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json)!;

    private static string ToJson(JsonNode node) => node.ToJsonString();
}
