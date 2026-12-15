using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>SCR-06 Expression: вычисление выражения над контекстом в поле item (§4.4).</summary>
[Block("SCR.Expression", "1.0.0", Category = "SCR", DisplayName = "Expression (выражение)")]
public sealed class ExpressionBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "SCR.Expression";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "expr": { "type": "string", "title": "Выражение", "examples": ["={{ $json.price * $json.qty }}"] },
            "targetField": { "type": "string", "default": "result" }
          },
          "required": ["expr"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var expr = ctx.Config.Get<string>("expr")
            ?? throw new InvalidOperationException("SCR.Expression: config.expr обязателен");
        var targetField = ctx.Config.Get<string>("targetField") ?? "result";

        var items = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = Engine.EvaluateToNode(expr, ExpressionBridge.Context(ctx, item, i));
            items.Add(new Item(json));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
