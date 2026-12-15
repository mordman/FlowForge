using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-15 SetFields: установка/переименование/удаление полей item (§1.4, §4.3).
/// Эталонная семантика: assignments [{ to, expr }] + op: set|rename|remove.</summary>
[Block("ETL.SetFields", "1.0.0", Category = "ETL", DisplayName = "SetFields (установка полей)")]
public sealed class SetFieldsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.SetFields";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "assignments": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "op": { "type": "string", "enum": ["set", "rename", "remove"], "default": "set" },
                  "to": { "type": "string", "title": "Целевой путь" },
                  "from": { "type": "string", "title": "Источник (rename)" },
                  "expr": { "type": "string", "title": "Выражение значения" },
                  "value": { "title": "Литеральное значение" }
                },
                "required": ["to"]
              }
            }
          },
          "required": ["assignments"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var assignments = ctx.Config["assignments"] as JsonArray
            ?? throw new InvalidOperationException("ETL.SetFields: config.assignments обязателен");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var json = item.Json.DeepClone().AsObject();

            foreach (var node in assignments)
            {
                var assignment = node as JsonObject
                    ?? throw new InvalidOperationException("ETL.SetFields: assignment должен быть объектом");
                var op = assignment.Get<string>("op") ?? "set";
                switch (op)
                {
                    case "set":
                    {
                        var to = assignment.Get<string>("to")
                            ?? throw new InvalidOperationException("ETL.SetFields: assignment.to обязателен");
                        JsonNode? value = assignment["value"] is { } literal
                            ? literal.DeepClone()
                            : assignment.Get<string>("expr") is { } expr
                                ? Engine.EvaluateToNode(expr, ectx)
                                : throw new InvalidOperationException("ETL.SetFields: нужен expr или value");
                        JsonPaths.Set(json, to, value);
                        break;
                    }
                    case "rename":
                    {
                        var from = assignment.Get<string>("from")
                            ?? throw new InvalidOperationException("ETL.SetFields: rename.from обязателен");
                        var to = assignment.Get<string>("to")
                            ?? throw new InvalidOperationException("ETL.SetFields: rename.to обязателен");
                        var value = JsonPaths.Get(json, from);
                        if (JsonPaths.Remove(json, from))
                            JsonPaths.Set(json, to, value);
                        break;
                    }
                    case "remove":
                    {
                        var to = assignment.Get<string>("to")
                            ?? throw new InvalidOperationException("ETL.SetFields: remove.to обязателен");
                        JsonPaths.Remove(json, to);
                        break;
                    }
                    default:
                        throw new InvalidOperationException("ETL.SetFields: неизвестный op '" + op + "'");
                }
            }

            items.Add(new Item(json));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
