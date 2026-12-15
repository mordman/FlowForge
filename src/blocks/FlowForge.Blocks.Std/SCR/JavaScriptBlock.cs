using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>SCR-02 JavaScript: Jint на item (мутация $json) или на все items (глобальный result) (§4.4).</summary>
[Block("SCR.JavaScript", "1.0.0", Category = "SCR", DisplayName = "JavaScript (Jint)")]
public sealed class JavaScriptBlock : IBlock
{
    private static readonly FlowForge.Expressions.ExpressionEngine Engine = new();

    public string TypeId => "SCR.JavaScript";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "code": { "type": "string", "title": "JS-код" },
            "mode": { "type": "string", "enum": ["perItem", "allItems"], "default": "perItem" }
          },
          "required": ["code"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var code = ctx.Config.Get<string>("code")
            ?? throw new InvalidOperationException("SCR.JavaScript: config.code обязателен");
        var mode = ctx.Config.Get<string>("mode") ?? "perItem";

        var items = new List<Item>();
        if (mode == "allItems")
        {
            ct.ThrowIfCancellationRequested();
            var result = Engine.ScriptResultArray(code, ExpressionBridge.Context(ctx));
            foreach (var element in result)
            {
                var json = element is JsonObject obj
                    ? obj.DeepClone().AsObject()
                    : new JsonObject { ["value"] = element?.DeepClone() };
                items.Add(new Item(json));
            }
        }
        else
        {
            for (var i = 0; i < ctx.Input.Items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = ctx.Input.Items[i];
                var json = Engine.ScriptJson(code, ExpressionBridge.Context(ctx, item, i))
                    ?? item.Json.DeepClone().AsObject();
                items.Add(new Item(json));
            }
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}
