using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-17 Limit: оставить первые/последние N items (§4.3).</summary>
[Block("ETL.Limit", "1.0.0", Category = "ETL", DisplayName = "Limit (первые N)")]
public sealed class LimitBlock : IBlock
{
    public string TypeId => "ETL.Limit";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "max": { "type": "integer", "default": 1, "minimum": 0, "title": "Сколько оставить" },
            "keep": { "type": "string", "enum": ["first", "last"], "default": "first" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var max = ctx.Config.Get<int?>("max") ?? 1;
        if (max < 0)
            throw new InvalidOperationException("ETL.Limit: max >= 0");
        var keep = ctx.Config.Get<string>("keep") ?? "first";

        List<Item> items = keep switch
        {
            "last" => [.. ctx.Input.Items.TakeLast(max)],
            _ => [.. ctx.Input.Items.Take(max)],
        };

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
