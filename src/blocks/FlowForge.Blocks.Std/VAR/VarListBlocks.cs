using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>VAR-03 AppendToList: накопление значения в список-переменную
/// (run/workflow scope, §4.6); value/expr — как VAR.Set.</summary>
[Block("VAR.AppendToList", "1.0.0", Category = "VAR", DisplayName = "AppendToList (накопление)")]
public sealed class AppendToListBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "VAR.AppendToList";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string" },
            "expr": { "type": "string", "title": "Выражение значения" },
            "value": { "title": "Литеральное значение" },
            "scope": { "type": "string", "enum": ["run", "workflow"], "default": "run" }
          },
          "required": ["name"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var name = ctx.Config.Get<string>("name")
            ?? throw new InvalidOperationException("VAR.AppendToList: config.name обязателен");
        var scope = ctx.Config.Get<string>("scope") ?? "run";
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());

        JsonNode? added = ctx.Config.Get<string>("expr") is { Length: > 0 } expr
            ? Engine.EvaluateToNode(expr, ectx)?.DeepClone()
            : ctx.Config["value"]?.DeepClone();

        var list = ctx.Vars.TryGet(name, out var current) && current is JsonArray array
            ? array
            : new JsonArray();
        if (added is not null)
            list.Add(added.DeepClone());
        ctx.Vars.Set(name, list.DeepClone(), scope);

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["name"] = name,
                ["count"] = list.Count,
            })],
        }));
    }
}

/// <summary>VAR-04 Counter: инкремент/декремент счётчика-переменной; выход — значение (§4.6).</summary>
[Block("VAR.Counter", "1.0.0", Category = "VAR", DisplayName = "Counter (счётчик)")]
public sealed class CounterBlock : IBlock
{
    public string TypeId => "VAR.Counter";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "name": { "type": "string" },
            "delta": { "type": "integer", "default": 1, "title": "Шаг (может быть отрицательным)" },
            "initial": { "type": "integer", "default": 0 },
            "scope": { "type": "string", "enum": ["run", "workflow"], "default": "run" }
          },
          "required": ["name"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var name = ctx.Config.Get<string>("name")
            ?? throw new InvalidOperationException("VAR.Counter: config.name обязателен");
        var delta = ctx.Config.Get<int?>("delta") ?? 1;
        var initial = ctx.Config.Get<int?>("initial") ?? 0;
        var scope = ctx.Config.Get<string>("scope") ?? "run";

        var current = ctx.Vars.TryGet(name, out var value) && value is JsonValue v &&
                      v.TryGetValue<long>(out var existing) ? existing : initial;
        var updated = current + delta;
        ctx.Vars.Set(name, JsonValue.Create(updated), scope);

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["name"] = name,
                ["value"] = updated,
            })],
        }));
    }
}
