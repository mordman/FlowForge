using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-03 IfElse: условное ветвление — порты true/false (§4.5).</summary>
[Block("FLW.IfElse", "1.0.0", Category = "FLW", DisplayName = "IfElse (ветвление)")]
public sealed class IfElseBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FLW.IfElse";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "condition": { "type": "string", "title": "Условие", "examples": ["={{ $json.age >= 18 }}"] }
          },
          "required": ["condition"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var condition = ctx.Config.Get<string>("condition")
            ?? throw new InvalidOperationException("FLW.IfElse: config.condition обязателен");

        var trueItems = new List<Item>();
        var falseItems = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            if (Engine.IsTrue(condition, ExpressionBridge.Context(ctx, item, i)))
                trueItems.Add(item);
            else
                falseItems.Add(item);
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["true"] = trueItems,
            ["false"] = falseItems,
        }));
    }
}
