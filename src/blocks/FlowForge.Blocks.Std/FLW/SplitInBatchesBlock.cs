using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-18 SplitInBatches: чанки размера batchSize; курсор — в run-переменных;
/// когда items исчерпаны — порт done со всеми items (n8n-семантика, §4.5).</summary>
[Block("FLW.SplitInBatches", "1.0.0", Category = "FLW", DisplayName = "SplitInBatches (циклы)")]
public sealed class SplitInBatchesBlock : IBlock
{
    public string TypeId => "FLW.SplitInBatches";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "batchSize": { "type": "integer", "default": 1, "minimum": 1, "title": "Размер чанка" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var batchSize = ctx.Config.Get<int?>("batchSize") ?? 1;
        if (batchSize <= 0)
            throw new InvalidOperationException("FLW.SplitInBatches: batchSize > 0");

        var cursorKey = "__splitInBatches:" + ctx.BlockId + ":cursor";
        var accumKey = "__splitInBatches:" + ctx.BlockId + ":accum";
        var items = ctx.Input.Items;

        var cursor = ctx.Vars.TryGet(cursorKey, out var cursorValue) && cursorValue is int position
            ? position
            : 0;

        if (cursor >= items.Count)
        {
            var done = Accumulate(ctx, accumKey);
            ctx.Vars.Set(cursorKey, 0, "run");
            ctx.Vars.Set(accumKey, new List<JsonObject>(), "run");
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["done"] = [.. done] }));
        }

        List<JsonObject> accum;
        if (ctx.Vars.TryGet(accumKey, out var accumValue) && accumValue is List<JsonObject> existing)
            accum = existing;
        else
            accum = [];

        var chunk = items.Skip(cursor).Take(batchSize).ToList();
        foreach (var item in chunk)
            accum.Add(item.Json.DeepClone().AsObject());

        ctx.Vars.Set(cursorKey, cursor + chunk.Count, "run");
        ctx.Vars.Set(accumKey, accum, "run");

        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = chunk }));
    }

    private static List<Item> Accumulate(BlockContext ctx, string accumKey)
    {
        if (!ctx.Vars.TryGet(accumKey, out var value) || value is not List<JsonObject> stored)
            return [];
        return [.. stored.Select(json => new Item(json.DeepClone().AsObject()))];
    }
}
