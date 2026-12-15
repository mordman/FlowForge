using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-21 ErrorTrigger: вход сценария ошибок; payload — контекст ошибки (§3.4).</summary>
[Block("FLW.ErrorTrigger", "1.0.0", Category = "FLW", DisplayName = "ErrorTrigger (сценарий ошибок)")]
public sealed class ErrorTriggerBlock : IBlock
{
    public string TypeId => "FLW.ErrorTrigger";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "payload": { "type": "object", "title": "Контекст ошибки (движок)" }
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
