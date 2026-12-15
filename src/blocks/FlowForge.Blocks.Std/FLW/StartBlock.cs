using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>FLW-01 Start: ручной запуск; входные параметры → первый item (§4.5, §3.1).</summary>
[Block("FLW.Start", "1.0.0", Category = "FLW", DisplayName = "Start (ручной запуск)")]
public sealed class StartBlock : IBlock
{
    public string TypeId => "FLW.Start";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "payload": { "type": "object", "title": "Параметры запуска (если нет входных items)" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.Input.Items.Count > 0)
            return Task.FromResult(Passthrough(ctx.Input.Items));

        var payload = ctx.Config["payload"] as JsonObject;
        var json = payload is null ? new JsonObject() : payload.DeepClone().AsObject();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(json)] }));
    }

    internal static BlockResult Passthrough(IReadOnlyList<Item> items)
        => new(new Dictionary<string, List<Item>> { ["main"] = [.. items] });
}
