using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-07 Parallel: все исходящие data-рёбра активируются движком конкурентно
/// (settings.maxConcurrency), Join/Merge собирает ветви (activation=all).</summary>
[Block("FLW.Parallel", "1.0.0", Category = "FLW", DisplayName = "Parallel (ветви)")]
public sealed class ParallelBlock : IBlock
{
    public string TypeId => "FLW.Parallel";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "branches": { "type": "integer", "minimum": 2, "title": "Ветви (каждая — отдельное ребро)" }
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
