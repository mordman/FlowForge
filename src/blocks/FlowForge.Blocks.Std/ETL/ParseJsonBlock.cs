using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-03 ParseJson: JSON-строка → разобранный объект item (§4.3). JMESPath — M1.2.</summary>
[Block("ETL.ParseJson", "1.0.0", Category = "ETL", DisplayName = "ParseJson (JSON-строка → item)")]
public sealed class ParseJsonBlock : IBlock
{
    public string TypeId => "ETL.ParseJson";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "sourceField": { "type": "string", "default": "text", "title": "Поле с JSON-строкой" },
            "replaceItem": { "type": "boolean", "default": true, "title": "Заменить json item" },
            "targetField": { "type": "string", "default": "parsed", "title": "Куда положить (если не заменять)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var sourceField = ctx.Config.Get<string>("sourceField") ?? "text";
        var replaceItem = ctx.Config.Get<bool?>("replaceItem") ?? true;
        var targetField = ctx.Config.Get<string>("targetField") ?? "parsed";

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var raw = item.Json[sourceField]?.ToString()
                ?? throw new InvalidOperationException("ETL.ParseJson: поле '" + sourceField + "' пусто");
            var parsed = JsonNode.Parse(raw)
                ?? throw new InvalidOperationException("ETL.ParseJson: некорректный JSON");
            var boxed = parsed switch
            {
                JsonObject o => o,
                JsonArray a => new JsonObject { ["array"] = a },
                _ => new JsonObject { ["value"] = parsed },
            };

            if (replaceItem)
            {
                items.Add(new Item(boxed));
            }
            else
            {
                var copy = item.Json.DeepClone().AsObject();
                copy[targetField] = boxed;
                items.Add(new Item(copy));
            }
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
