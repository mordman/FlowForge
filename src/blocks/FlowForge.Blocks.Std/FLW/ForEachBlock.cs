using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-05 ForEach: per-item поток — движок исполняет узел на каждый item
/// (config.parallel — ограниченный параллелизм, onError=continueErrorOutput изолирует ошибки).</summary>
[Block("FLW.ForEach", "1.0.0", Category = "FLW", DisplayName = "ForEach (по элементам)")]
public sealed class ForEachBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FLW.ForEach";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "parallel": { "type": "integer", "default": 1, "minimum": 1, "maximum": 32,
              "title": "Параллельных исполнений (узел itemMode=perItem)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var items = new List<Item>();
        var index = 0;
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json["__loopIndex"] = index++;
            items.Add(new Item(json) { BinaryRefs = item.BinaryRefs, Lineage = item.Lineage });
        }

        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
