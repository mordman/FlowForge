using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-08 Join: собирает ветви — activation=all (ждёт партию с каждой активной
/// ветви), движок конкатенирует партии; missingBranchPolicy: wait|skip|empty (§1.4).</summary>
[Block("FLW.Join", "1.0.0", Category = "FLW", DisplayName = "Join (сбор ветвей)")]
public sealed class JoinBlock : IBlock
{
    public string TypeId => "FLW.Join";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["append", "first", "last"], "default": "append" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [.. ctx.Input.Items] }));
    }
}
