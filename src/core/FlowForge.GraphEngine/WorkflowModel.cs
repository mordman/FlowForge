using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.GraphEngine;

/// <summary>DSL-определение сценария (§1): парсится из workflow JSON без потерь.</summary>
public sealed record WorkflowDefinition(
    string SchemaVersion,
    WorkflowMetadata Metadata,
    IReadOnlyList<WorkflowParam> Params,
    IReadOnlyList<WorkflowVar> Vars,
    WorkflowSettings Settings,
    IReadOnlyList<GraphNodeDef> Nodes,
    IReadOnlyList<GraphEdgeDef> Edges,
    IReadOnlyList<EventHandlerRule> EventHandlers,
    IReadOnlyDictionary<string, JsonObject>? Environments = null,
    IReadOnlyList<ExecutionGroupDef>? Groups = null)
{
    public string Id => Metadata.Id;
    public string Version => Metadata.Version;

    public JsonObject ToJson() => new()
    {
        ["schemaVersion"] = SchemaVersion,
        ["metadata"] = new JsonObject
        {
            ["id"] = Metadata.Id,
            ["name"] = Metadata.Name,
            ["description"] = Metadata.Description,
            ["version"] = Metadata.Version,
        },
        ["params"] = new JsonArray([.. Params.Select(p => new JsonObject
        {
            ["name"] = p.Name, ["type"] = p.Type, ["title"] = p.Title,
            ["default"] = p.Default?.DeepClone(), ["required"] = p.Required,
        })]),
        ["vars"] = new JsonArray([.. Vars.Select(v => new JsonObject
        {
            ["name"] = v.Name, ["scope"] = v.Scope, ["value"] = v.Value?.DeepClone(),
        })]),
        ["settings"] = new JsonObject
        {
            ["executionTimeoutMs"] = Settings.ExecutionTimeoutMs,
            ["maxConcurrency"] = Settings.MaxConcurrency,
            ["timezone"] = Settings.Timezone,
            ["errorWorkflowId"] = Settings.ErrorWorkflowId,
        },
        ["graph"] = new JsonObject
        {
            ["nodes"] = new JsonArray([.. Nodes.Select(n =>
        {
            var node = new JsonObject
            {
                ["id"] = n.Id, ["type"] = n.Type, ["version"] = n.Version, ["title"] = n.Title,
                ["config"] = n.Config.DeepClone(),
                ["itemMode"] = n.ItemMode, ["onError"] = n.OnError, ["activation"] = n.Activation,
                ["missingBranchPolicy"] = n.MissingBranchPolicy, ["executeOnce"] = n.ExecuteOnce,
                ["checkpoint"] = n.Checkpoint, ["idempotencyKey"] = n.IdempotencyKey,
                ["group"] = n.Group,
            };
            if (n.Policies is { } policies)   // K2: node-политики терялись при сохранении
                node["policies"] = PoliciesJson(policies);
            return node;
        })]),
            ["edges"] = new JsonArray([.. Edges.Select(e => new JsonObject
            {
                ["from"] = e.From, ["to"] = e.To, ["type"] = e.Type, ["condition"] = e.Condition,
                ["expr"] = e.Expr,
            })]),
            ["groups"] = new JsonArray([.. (Groups ?? []).Select(g => new JsonObject
            {
                ["id"] = g.Id, ["title"] = g.Title, ["color"] = g.Color, ["concurrency"] = g.Concurrency,
            })]),
        },
        // K2 (аудит 2026-12-29): секции settings/vars/eventHandlers и node-политики не
        // сериализовались — сценарий, сохранённый через API/редактор, терял их при перезагрузке
        ["eventHandlers"] = new JsonArray([.. EventHandlers.Select(h => new JsonObject
        {
            ["event"] = h.Event, ["action"] = h.Action, ["workflowId"] = h.WorkflowId,
            ["payload"] = h.Payload?.DeepClone(),
        })]),
        ["environments"] = Environments is null ? null : new JsonObject(
            Environments.ToDictionary(kv => kv.Key, kv => kv.Value.DeepClone())),
    };

    public static WorkflowDefinition Parse(JsonObject json)
    {
        var metadata = json["metadata"]?.AsObject() ?? throw new InvalidOperationException("DSL: нет metadata");
        var graph = json["graph"]?.AsObject() ?? throw new InvalidOperationException("DSL: нет graph");
        var nodesJson = graph["nodes"]?.AsArray() ?? throw new InvalidOperationException("DSL: нет graph.nodes");
        var edgesJson = graph["edges"]?.AsArray() ?? throw new InvalidOperationException("DSL: нет graph.edges");

        var nodes = new List<GraphNodeDef>();
        foreach (var n in nodesJson)
        {
            var obj = (n ?? throw new InvalidOperationException("DSL: null-узел")).AsObject();
            nodes.Add(new GraphNodeDef(
                Id: obj.Get<string>("id") ?? throw new InvalidOperationException("DSL: узел без id"),
                Type: obj.Get<string>("type") ?? throw new InvalidOperationException("DSL: узел без type"),
                obj.Get<string>("version") ?? "1.0.0",
                obj.Get<string>("title") ?? "",
                obj["config"]?.DeepClone().AsObject() ?? [],
                obj.Get<string>("itemMode"),
                obj.Get<string>("onError"),
                obj.Get<string>("activation"),
                obj.Get<string>("missingBranchPolicy"),
                obj.Get<bool?>("executeOnce") ?? false,
                obj.Get<bool?>("checkpoint") ?? false,
                obj.Get<string>("idempotencyKey"),
                ParsePolicies(obj["policies"]?.AsObject()),
                obj.Get<string>("group")));
        }

        var edges = new List<GraphEdgeDef>();
        foreach (var e in edgesJson)
        {
            var obj = (e ?? throw new InvalidOperationException("DSL: null-ребро")).AsObject();
            edges.Add(new GraphEdgeDef(
                From: obj.Get<string>("from") ?? throw new InvalidOperationException("DSL: ребро без from"),
                To: obj.Get<string>("to") ?? throw new InvalidOperationException("DSL: ребро без to"),
                Type: obj.Get<string>("type") ?? "data",
                Condition: obj.Get<string>("condition") ?? "onSuccess",
                Expr: obj.Get<string>("expr")));
        }

        return new WorkflowDefinition(
            json.Get<string>("schemaVersion") ?? "1.0",
            new WorkflowMetadata(
                SafeId(metadata.Get<string>("id") ?? throw new InvalidOperationException("DSL: metadata.id")),
                metadata.Get<string>("name") ?? "",
                metadata.Get<string>("description") ?? "",
                metadata.Get<string>("version") ?? "1.0.0"),
            [.. (json["params"]?.AsArray() ?? []).Select(p => p!.AsObject()).Select(p => new WorkflowParam(
                p.Get<string>("name") ?? throw new InvalidOperationException("DSL: param без name"),
                p.Get<string>("type") ?? "string",
                p.Get<string>("title") ?? "",
                p["default"],
                p.Get<bool?>("required") ?? false))],
            [.. (json["vars"]?.AsArray() ?? []).Select(v => v!.AsObject()).Select(v => new WorkflowVar(
                v.Get<string>("name") ?? throw new InvalidOperationException("DSL: var без name"),
                v.Get<string>("scope") ?? "run",
                v["value"]))],
            ParseSettings(json["settings"]?.AsObject()),
            nodes,
            edges,
            [.. (json["eventHandlers"]?.AsArray() ?? []).Select(h => h!.AsObject()).Select(h => new EventHandlerRule(
                h.Get<string>("event") ?? "",
                h.Get<string>("action") ?? "",
                h.Get<string>("workflowId") ?? "",
                h["payload"]?.DeepClone().AsObject()))],
            ParseEnvironments(json["environments"]?.AsObject()),
            [.. (graph["groups"]?.AsArray() ?? []).Select(g => g!.AsObject()).Select(g => new ExecutionGroupDef(
                g.Get<string>("id") ?? throw new InvalidOperationException("DSL: group без id"),
                g.Get<string>("title") ?? "",
                g.Get<string>("color"),
                g.Get<int?>("concurrency")))]);
    }

    /// <summary>§6: environments.dev/test/prod → переопределение дефолтов params.</summary>
    private static IReadOnlyDictionary<string, JsonObject>? ParseEnvironments(JsonObject? environments)
    {
        if (environments is null || environments.Count == 0)
            return null;
        var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (name, value) in environments)
        {
            if (value?.AsObject() is not { } overrides)
                throw new InvalidOperationException($"DSL: environments.{name} должен быть объектом");
            result[name] = overrides.DeepClone().AsObject();
        }
        return result;
    }

    private static BlockPolicies? ParsePolicies(JsonObject? policies) => policies is null ? null : new BlockPolicies(
        TimeoutMs: policies.Get<int?>("timeoutMs"),
        RetryOnFail: policies["retryOnFail"]?.AsObject() is { } retry ? new RetryPolicy(
            retry.Get<int?>("times") ?? 3,
            retry.Get<int?>("intervalMs") ?? 1000,
            retry.Get<string>("backoff") ?? "exponential",
            retry.Get<int?>("jitterMs") ?? 0) : null,
        CircuitBreaker: policies["circuitBreaker"]?.AsObject() is { } cb ? new CircuitBreakerPolicy(
            cb.Get<int?>("failureThreshold") ?? 5,
            cb.Get<int?>("samplingWindowMs") ?? 30_000,
            cb.Get<int?>("breakMs") ?? 30_000) : null,
        Throttle: policies["throttle"]?.AsObject() is { } th ? new ThrottlePolicy(
            th.Get<int?>("maxParallel") ?? 1) : null,
        Bulkhead: policies["bulkhead"]?.AsObject() is { } bh ? new BulkheadPolicy(
            bh.Get<int?>("maxParallel") ?? 1,
            bh.Get<int?>("queueSize") ?? 0) : null);

    /// <summary>S2 (аудит 2026-12-29): metadata.id попадает в Path.Combine git-sync («{id}.json»)
    /// и URL — traversal («../», «a/../b», ведущие точки) не должен проходить парсинг DSL.</summary>
    private static readonly System.Text.RegularExpressions.Regex SafeIdRegex =
        new("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    internal static string SafeId(string id) => SafeIdRegex.IsMatch(id)
        ? id
        : throw new InvalidOperationException(
            $"DSL: metadata.id «{id}» небезопасен: допустимы латиница/цифры/«-._», без путей и ведущей точки");

    /// <summary>K2 (аудит 2026-12-29): сериализация node-политик (timeout/retry/circuit-breaker/throttle/bulkhead).</summary>
    private static JsonObject PoliciesJson(BlockPolicies p) => new()
    {
        ["timeoutMs"] = p.TimeoutMs,
        ["retryOnFail"] = p.RetryOnFail is { } retry ? new JsonObject
        {
            ["times"] = retry.Times, ["intervalMs"] = retry.IntervalMs,
            ["backoff"] = retry.Backoff, ["jitterMs"] = retry.JitterMs,
        } : null,
        ["circuitBreaker"] = p.CircuitBreaker is { } cb ? new JsonObject
        {
            ["failureThreshold"] = cb.FailureThreshold, ["samplingWindowMs"] = cb.SamplingWindowMs,
            ["breakMs"] = cb.BreakMs,
        } : null,
        ["throttle"] = p.Throttle is { } th ? new JsonObject { ["maxParallel"] = th.MaxParallel } : null,
        ["bulkhead"] = p.Bulkhead is { } bh ? new JsonObject
        {
            ["maxParallel"] = bh.MaxParallel, ["queueSize"] = bh.QueueSize,
        } : null,
    };

    private static WorkflowSettings ParseSettings(JsonObject? settings) => new(
        ExecutionTimeoutMs: settings?.Get<int?>("executionTimeoutMs") ?? 3_600_000,
        MaxConcurrency: settings?.Get<int?>("maxConcurrency") ?? 4,
        Timezone: settings?.Get<string>("timezone") ?? "Europe/Moscow",
        ErrorWorkflowId: settings?.Get<string>("errorWorkflowId"));
}

public sealed record WorkflowMetadata(string Id, string Name, string Description, string Version);

public sealed record WorkflowParam(string Name, string Type, string Title, JsonNode? Default, bool Required);

public sealed record WorkflowVar(string Name, string Scope, JsonNode? Value);

public sealed record WorkflowSettings(
    int ExecutionTimeoutMs,
    int MaxConcurrency,
    string Timezone,
    string? ErrorWorkflowId);

public sealed record EventHandlerRule(string Event, string Action, string WorkflowId, JsonObject? Payload);
