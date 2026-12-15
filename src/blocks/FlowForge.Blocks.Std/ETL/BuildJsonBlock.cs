using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-04 BuildJson: сборка JSON по шаблону; строковые значения — выражения (§4.3).</summary>
[Block("ETL.BuildJson", "1.0.0", Category = "ETL", DisplayName = "BuildJson (по шаблону)")]
public sealed class BuildJsonBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.BuildJson";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "template": { "type": "object", "title": "Шаблон (строки = выражения)" }
          },
          "required": ["template"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var template = ctx.Config["template"] as JsonObject
            ?? throw new InvalidOperationException("ETL.BuildJson: config.template обязателен");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var built = Materialize(template, Engine, ectx) as JsonObject
                ?? throw new InvalidOperationException("ETL.BuildJson: template должен быть объектом");
            items.Add(new Item(built));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    internal static JsonNode? Materialize(JsonNode? node, ExpressionEngine engine, ExpressionContext ctx) => node switch
    {
        JsonObject o => MaterializeObject(o, engine, ctx),
        JsonArray a => MaterializeArray(a, engine, ctx),
        JsonValue v when v.TryGetValue<string>(out var s) => engine.EvaluateToNode(s, ctx),
        _ => node?.DeepClone(),
    };

    private static JsonObject MaterializeObject(JsonObject obj, ExpressionEngine engine, ExpressionContext ctx)
    {
        var result = new JsonObject();
        foreach (var (key, value) in obj)
            result[key] = Materialize(value, engine, ctx);
        return result;
    }

    private static JsonArray MaterializeArray(JsonArray array, ExpressionEngine engine, ExpressionContext ctx)
    {
        var result = new JsonArray();
        foreach (var value in array)
            result.Add(Materialize(value, engine, ctx));
        return result;
    }
}
