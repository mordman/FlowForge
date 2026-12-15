using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-04 Switch: многовариантный выбор — порт на маршрут + fallback (§4.5).</summary>
[Block("FLW.Switch", "1.0.0", Category = "FLW", DisplayName = "Switch (выбор ветки)")]
public sealed class SwitchBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FLW.Switch";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["expr", "value"], "default": "expr" },
            "routes": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "expr": { "type": "string", "title": "Выражение (mode=expr)" },
                  "field": { "type": "string", "title": "Поле (mode=value)" },
                  "value": { "title": "Ожидаемое значение (mode=value)" }
                },
                "required": ["name"]
              }
            },
            "fallback": { "type": "boolean", "default": true, "title": "Порт fallback при отсутствии совпадений" }
          },
          "required": ["routes"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var mode = ctx.Config.Get<string>("mode") ?? "expr";
        var routes = ctx.Config["routes"] as JsonArray
            ?? throw new InvalidOperationException("FLW.Switch: config.routes обязателен");
        var fallback = ctx.Config.Get<bool?>("fallback") ?? true;

        var ports = new Dictionary<string, List<Item>>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var ectx = ExpressionBridge.Context(ctx, item, i);

            string? matched = null;
            foreach (var routeNode in routes)
            {
                var route = routeNode as JsonObject
                    ?? throw new InvalidOperationException("FLW.Switch: route должен быть объектом");
                var ok = mode == "value"
                    ? ValueMatches(route, item.Json)
                    : Engine.IsTrue(route.Get<string>("expr") ?? "false", ectx);
                if (ok)
                {
                    matched = route.Get<string>("name");
                    break;
                }
            }

            var port = matched ?? (fallback ? "fallback" : null);
            if (port is null) continue;
            if (!ports.TryGetValue(port, out var list))
                ports[port] = list = [];
            list.Add(item);
        }

        return Task.FromResult(new BlockResult(ports));
    }

    private static bool ValueMatches(JsonObject route, JsonObject json)
    {
        var field = route.Get<string>("field");
        var expected = route["value"];
        var actual = field is null ? null : JsonPaths.Get(json, field);
        return actual?.ToJsonString() == expected?.ToJsonString();
    }
}
