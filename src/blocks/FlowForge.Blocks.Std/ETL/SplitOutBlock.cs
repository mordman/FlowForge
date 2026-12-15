using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-16 SplitOut: массив в поле → отдельные items (аналог n8n Split Out, §4.3).</summary>
[Block("ETL.SplitOut", "1.0.0", Category = "ETL", DisplayName = "SplitOut (массив → items)")]
public sealed class SplitOutBlock : IBlock
{
    public string TypeId => "ETL.SplitOut";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "field": { "type": "string", "default": "data", "title": "Поле с массивом" },
            "includeNoItems": { "type": "boolean", "default": false, "title": "Пустой массив → один пустой item" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var field = ctx.Config.Get<string>("field") ?? "data";
        var includeNoItems = ctx.Config.Get<bool?>("includeNoItems") ?? false;

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var value = JsonPaths.Get(item.Json, field);
            switch (value)
            {
                case JsonArray array when array.Count > 0:
                    foreach (var element in array)
                    {
                        var json = element is JsonObject obj
                            ? obj.DeepClone().AsObject()
                            : new JsonObject { ["value"] = element?.DeepClone() };
                        items.Add(new Item(json)
                        {
                            Lineage = [.. item.Lineage, new LineageEntry(ctx.BlockId, "main")],
                        });
                    }
                    break;

                case JsonArray:
                    if (includeNoItems)
                        items.Add(new Item(new JsonObject())
                        {
                            Lineage = [.. item.Lineage, new LineageEntry(ctx.BlockId, "main")],
                        });
                    break;

                default:
                    items.Add(item);
                    break;
            }
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
