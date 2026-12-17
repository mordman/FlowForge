using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>OPS-02 Metric: счётчик/гейдж/гистограмма с тегами (§11.1);
/// IMetricsRecorder (InMemory — dev; OpenTelemetry — M5.2).</summary>
[Block("OPS.Metric", "1.0.0", Category = "OPS", DisplayName = "Metric (метрика)")]
public sealed class MetricBlock(IMetricsRecorder metrics) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "OPS.Metric";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string", "title": "Имя метрики" },
            "kind": { "type": "string", "enum": ["counter", "gauge", "histogram"], "default": "counter" },
            "value": { "type": "number", "default": 1, "title": "Значение (выражение)" },
            "tags": { "type": "object", "title": "Теги (значения — выражения)" }
          },
          "required": ["name"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var name = Engine.Interpolate(ctx.Config.Get<string>("name")
            ?? throw new InvalidOperationException("OPS.Metric: config.name обязателен"), ectx);
        var kind = ctx.Config.Get<string>("kind") ?? "counter";
        double value = 1.0;
        switch (ctx.Config["value"])
        {
            case JsonValue small when small.TryGetValue<int>(out var i):   // JsonValue<T> строго типизирован
                value = i;
                break;
            case JsonValue longValue when longValue.TryGetValue<long>(out var l):
                value = l;
                break;
            case JsonValue number when number.TryGetValue<double>(out var d):
                value = d;
                break;
            case JsonValue template when template.TryGetValue<string>(out var s)
                                        && s.Length > 0:
                if (double.TryParse(Engine.Interpolate(s, ectx).Replace(',', '.'), out var parsed))
                    value = parsed;
                break;
        }

        var tags = new Dictionary<string, string>();
        foreach (var (key, tagValue) in ctx.Config.Get<JsonObject?>("tags") ?? [])
            tags[key] = Engine.Interpolate(tagValue?.ToString() ?? "", ectx);

        switch (kind)
        {
            case "counter": metrics.Increment(name, value, tags); break;
            case "gauge": metrics.Gauge(name, value, tags); break;
            case "histogram": metrics.Observe(name, value, tags); break;
            default: throw new InvalidOperationException($"OPS.Metric: неизвестный тип {kind}");
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["metric"] = name, ["kind"] = kind, ["value"] = value }),
        ]}));
    }
}

/// <summary>OPS-04 HealthCheck: живость зависимости — http (GET, ожидаемый код)
/// или tcp (connect) с латентностью (§4.19).</summary>
[Block("OPS.HealthCheck", "1.0.0", Category = "OPS", DisplayName = "HealthCheck (живость)")]
public sealed class HealthCheckBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "OPS.HealthCheck";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "target": { "type": "string", "title": "URL (http://…) или host:port (tcp)" },
            "kind": { "type": "string", "enum": ["http", "tcp"], "default": "http" },
            "expectedStatus": { "type": "integer", "default": 200 },
            "timeoutMs": { "type": "integer", "default": 3000 }
          },
          "required": ["target"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var target = Engine.Interpolate(ctx.Config.Get<string>("target")
            ?? throw new InvalidOperationException("OPS.HealthCheck: config.target обязателен"), ectx);
        var kind = ctx.Config.Get<string>("kind")
            ?? (target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "http" : "tcp");
        var expected = ctx.Config.Get<int?>("expectedStatus") ?? 200;
        var timeoutMs = Math.Max(100, ctx.Config.Get<int?>("timeoutMs") ?? 3000);

        var stopwatch = Stopwatch.StartNew();
        bool healthy;
        string detail;
        if (kind == "http")
        {
            using var client = ctx.Http.CreateClient("health");
            client.Timeout = TimeSpan.FromMilliseconds(timeoutMs);
            try
            {
                using var response = await client.GetAsync(target, ct);
                healthy = (int)response.StatusCode == expected;
                detail = $"HTTP {(int)response.StatusCode}";
            }
            catch (Exception ex)
            {
                healthy = false;
                detail = ex.Message;
            }
        }
        else
        {
            var parts = target.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[1], out var port))
                throw new InvalidOperationException("OPS.HealthCheck: tcp-цель — host:port");
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var connect = tcp.ConnectAsync(parts[0], port, ct).AsTask();
                if (await Task.WhenAny(connect, Task.Delay(timeoutMs, ct)) != connect)
                    throw new TimeoutException("tcp connect timeout");
                await connect;
                healthy = true;
                detail = "tcp connected";
            }
            catch (Exception ex)
            {
                healthy = false;
                detail = ex.Message;
            }
        }
        stopwatch.Stop();

        var receipt = new Item(new JsonObject
        {
            ["target"] = target,
            ["healthy"] = healthy,
            ["detail"] = detail,
            ["latencyMs"] = stopwatch.ElapsedMilliseconds,
        });
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["healthy"] = healthy ? [receipt] : [],
            ["unhealthy"] = healthy ? [] : [receipt],
        });
    }
}

/// <summary>OPS-05 OpsAlert: алерт дежурному (webhook POST, severity) (§4.19).</summary>
[Block("OPS.OpsAlert", "1.0.0", Category = "OPS", DisplayName = "OpsAlert (алерт)")]
public sealed class OpsAlertBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "OPS.OpsAlert";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "webhook": { "type": "string", "title": "Webhook дежурки (выражение)" },
            "severity": { "type": "string", "enum": ["info", "warning", "critical"], "default": "warning" },
            "message": { "type": "string", "title": "Текст (выражение)" },
            "dedupeKey": { "type": "string", "title": "Ключ дедупликации (выражение)" }
          },
          "required": ["webhook", "message"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var webhook = Engine.Interpolate(ctx.Config.Get<string>("webhook")
            ?? throw new InvalidOperationException("OPS.OpsAlert: config.webhook обязателен"), ectx);
        var message = Engine.Interpolate(ctx.Config.Get<string>("message")
            ?? throw new InvalidOperationException("OPS.OpsAlert: config.message обязателен"), ectx);
        var severity = ctx.Config.Get<string>("severity") ?? "warning";
        var dedupeKey = ctx.Config.Get<string>("dedupeKey") is { Length: > 0 } keyTemplate
            ? Engine.Interpolate(keyTemplate, ectx) : null;

        var payload = new JsonObject
        {
            ["severity"] = severity,
            ["message"] = message,
            ["workflowId"] = ctx.WorkflowId,
            ["runId"] = ctx.RunId,
            ["dedupeKey"] = dedupeKey,
        };
        using var client = ctx.Http.CreateClient("ops");
        using var response = await client.PostAsync(webhook,
            new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        response.EnsureSuccessStatusCode();

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["alerted"] = true,
                ["severity"] = severity,
                ["status"] = (int)response.StatusCode,
            }),
        ]});
    }
}
