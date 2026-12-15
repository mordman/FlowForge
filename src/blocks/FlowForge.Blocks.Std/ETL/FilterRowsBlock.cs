using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-08 FilterRows: фильтрация items по выражению (JS-truthiness, §1.4/§4.3).</summary>
[Block("ETL.FilterRows", "1.0.0", Category = "ETL", DisplayName = "FilterRows (фильтр по выражению)")]
public sealed class FilterRowsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.FilterRows";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "condition": { "type": "string", "title": "Условие (выражение)", "examples": ["={{ $json.amount > 100 }}"] }
          },
          "required": ["condition"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var condition = ctx.Config.Get<string>("condition")
            ?? throw new InvalidOperationException("ETL.FilterRows: config.condition обязателен");

        var kept = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            if (Engine.IsTrue(condition, ExpressionBridge.Context(ctx, item, i)))
                kept.Add(item);
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = kept }));
    }
}
