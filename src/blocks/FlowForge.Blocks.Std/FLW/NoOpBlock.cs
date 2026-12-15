using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-22 NoOp: пропуск (§4.5).</summary>
[Block("FLW.NoOp", "1.0.0", Category = "FLW", DisplayName = "NoOp (пропуск)")]
public sealed class NoOpBlock : IBlock
{
    public string TypeId => "FLW.NoOp";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "dropItems": { "type": "boolean", "default": false, "title": "Выбросить items (один пустой на выход)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.Config.Get<bool?>("dropItems") == true)
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [new Item([])] }));

        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
    }
}
