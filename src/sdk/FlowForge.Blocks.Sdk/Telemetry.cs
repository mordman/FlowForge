using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FlowForge.Blocks;

/// <summary>
/// Единая точка эмиссии телеметрии (§11.4 ТЗ, код дословно + Tags-расширение).
/// Метрики — allow-list labels (§11.3), run.id/block.id/имена файлов как labels запрещены.
/// </summary>
public static class Telemetry
{
    public static readonly ActivitySource Blocks = new("FlowForge.Blocks");
    private static readonly Meter Meter = new("FlowForge.Blocks");
    public static readonly Histogram<double> BlockDuration =
        Meter.CreateHistogram<double>("flowforge.block.duration", "s");
    public static readonly Counter<long> BlockExecutions =
        Meter.CreateCounter<long>("flowforge.block.executions");
    public static readonly Counter<long> BlockErrors =
        Meter.CreateCounter<long>("flowforge.block.errors");
    public static readonly Counter<long> BlockRetries =
        Meter.CreateCounter<long>("flowforge.block.retries");
    public static readonly Counter<long> BlockTimeouts =
        Meter.CreateCounter<long>("flowforge.block.timeouts");
}

public static class TelemetryTags
{
    /// <summary>
    /// Теги по §11.1: service.name, tenant.id, workflow (slug), block.type, attempt, outcome…
    /// Высококардинальные (run.id, block.id) не входят — только в логи/трейсы.
    /// Доп. аргументы: BlockOutcome → outcome; int → retry.attempt;
    /// первая строка → reason, вторая → exception (уникальные ключи, allow-list §11.3).
    /// </summary>
    public static KeyValuePair<string, object?>[] Tags(this BlockContext ctx, params object?[] extra)
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("block.type", ctx.BlockType),
            new("workflow", ctx.WorkflowId),
            new("tenant", ctx.TenantId),
            new("attempt", ctx.Attempt),
        };
        var reasonUsed = false;
        foreach (var value in extra)
        {
            if (value is null) continue;
            switch (value)
            {
                case BlockOutcome outcome:
                    tags.Add(new("outcome", outcome.ToString()));
                    break;
                case int retryAttempt:
                    tags.Add(new("retry.attempt", retryAttempt));
                    break;
                case string s when !reasonUsed:
                    reasonUsed = true;
                    tags.Add(new("reason", s));
                    break;
                case string s:
                    tags.Add(new("exception", s));
                    break;
            }
        }
        return [.. tags];
    }
}
