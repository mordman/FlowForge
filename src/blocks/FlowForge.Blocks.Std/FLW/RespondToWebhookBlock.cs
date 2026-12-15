using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-20 RespondToWebhook: ответ вебхуку — дескриптор __webhookResponse на item;
/// доставляет его оркестратор (M1.3, §3.2: один ответ, поздний → 409/410).</summary>
[Block("FLW.RespondToWebhook", "1.0.0", Category = "FLW", DisplayName = "RespondToWebhook (ответ вебхуку)")]
public sealed class RespondToWebhookBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FLW.RespondToWebhook";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "statusCode": { "type": "integer", "default": 200 },
            "body": { "type": "string", "title": "Шаблон тела (выражение или интерполяция)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var statusCode = ctx.Config.Get<int?>("statusCode") ?? 200;
        var bodyTemplate = ctx.Config.Get<string>("body");

        var items = new List<Item>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var json = item.Json.DeepClone().AsObject();
            if (i == 0)
                json["__webhookResponse"] = Response(statusCode, bodyTemplate, ctx, item);
            items.Add(new Item(json));
        }

        if (items.Count == 0)
        {
            var response = new JsonObject
            {
                ["__webhookResponse"] = Response(statusCode, bodyTemplate, ctx, null),
            };
            items.Add(new Item(response));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    private static JsonObject Response(int statusCode, string? bodyTemplate, BlockContext ctx, Item? item)
    {
        JsonNode? body;
        if (bodyTemplate is null)
            body = item?.Json.DeepClone().AsObject();
        else
            body = Engine.EvaluateToNode(bodyTemplate, ExpressionBridge.Context(ctx, item));
        return new JsonObject
        {
            ["statusCode"] = statusCode,
            ["body"] = body,
        };
    }
}
