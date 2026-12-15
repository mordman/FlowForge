using System.Text.Json.Nodes;

namespace FlowForge.Expressions;

/// <summary>
/// Контекст выражения (§2): $json, $item, $items, $('Узел')/$node, $vars, $params, $env,
/// $secrets.ref, $now, $today, $execution, $workflow, $trigger. Данные сериализуются в движок
/// как JSON; секреты — только JIT через SecretResolver (§7), в предпросмотре — [REDACTED].
/// </summary>
public sealed class ExpressionContext
{
    public JsonObject? Json { get; init; }
    public int ItemIndex { get; init; }
    public string? ItemId { get; init; }
    public IReadOnlyList<JsonObject> Items { get; init; } = [];
    public IReadOnlyDictionary<string, JsonObject> NodeOutputs { get; init; } = new Dictionary<string, JsonObject>();
    public IReadOnlyDictionary<string, object?> Vars { get; init; } = new Dictionary<string, object?>();
    public IReadOnlyDictionary<string, object?> Params { get; init; } = new Dictionary<string, object?>();
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;
    public string RunId { get; init; } = "";
    public int RunIndex { get; init; }
    public string WorkflowId { get; init; } = "";
    public string WorkflowName { get; init; } = "";
    public string NodeId { get; init; } = "";
    public string NodeName { get; init; } = "";
    public JsonObject? Trigger { get; init; }
    public Func<string, string>? SecretResolver { get; init; }

    /// <summary>Предпросмотр (редактор): $secrets.ref всегда [REDACTED], резолвер не вызывается.</summary>
    public bool Preview { get; init; }
}
