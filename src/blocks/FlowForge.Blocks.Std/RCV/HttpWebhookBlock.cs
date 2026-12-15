using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>RCV-08 HttpWebhook: входящий вебхук (§3.2). Роутинг/активацию даёт движок (M1.3):
/// блок в run-контексте пропускает payload дальше; в §3.2 один ответ, поздний — 409/410.</summary>
[Block("RCV.HttpWebhook", "1.0.0", Category = "RCV", DisplayName = "HttpWebhook (входящий вебхук)")]
public sealed class HttpWebhookBlock : IBlock
{
    public string TypeId => "RCV.HttpWebhook";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "method": { "type": "string", "enum": ["GET", "POST", "PUT", "PATCH", "DELETE"], "default": "POST" },
            "path": { "type": "string", "title": "Путь маршрута (назначает движок)" },
            "responseMode": { "type": "string", "enum": ["onReceived", "lastNode", "responseNode"], "default": "lastNode" },
            "payload": { "type": "object", "title": "Тестовый payload (без движка)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(StartBlock.Passthrough(ctx.Input.Items));

        var payload = ctx.Config["payload"] as JsonObject;
        var json = payload is null ? new JsonObject() : payload.DeepClone().AsObject();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(json)] }));
    }
}
