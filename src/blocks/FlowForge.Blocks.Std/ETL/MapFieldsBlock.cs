using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-07 MapFields: маппинг полей между схемами; from — путь, expr — выражение (§4.3).</summary>
[Block("ETL.MapFields", "1.0.0", Category = "ETL", DisplayName = "MapFields (маппинг полей)")]
public sealed class MapFieldsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.MapFields";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mappings": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "from": { "type": "string", "title": "Путь источника" },
                  "to": { "type": "string", "title": "Путь приёмника" },
                  "expr": { "type": "string", "title": "Выражение вместо from" }
                },
                "required": ["to"]
              }
            },
            "keepUnmapped": { "type": "boolean", "default": false, "title": "Сохранять прочие поля" }
          },
          "required": ["mappings"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var mappings = ctx.Config["mappings"] as JsonArray
            ?? throw new InvalidOperationException("ETL.MapFields: config.mappings обязателен");
        var keepUnmapped = ctx.Config.Get<bool?>("keepUnmapped") ?? false;

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var target = keepUnmapped ? item.Json.DeepClone().AsObject() : new JsonObject();

            foreach (var mappingNode in mappings)
            {
                var mapping = mappingNode as JsonObject
                    ?? throw new InvalidOperationException("ETL.MapFields: mapping должен быть объектом");
                var to = mapping.Get<string>("to")
                    ?? throw new InvalidOperationException("ETL.MapFields: mapping.to обязателен");

                JsonNode? value;
                if (mapping.Get<string>("expr") is { } expr)
                    value = Engine.EvaluateToNode(expr, ectx);
                else if (mapping.Get<string>("from") is { } from)
                    value = JsonPaths.Get(item.Json, from)?.DeepClone();
                else
                    throw new InvalidOperationException("ETL.MapFields: нужен from или expr");

                JsonPaths.Set(target, to, value);
            }

            items.Add(new Item(target));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
