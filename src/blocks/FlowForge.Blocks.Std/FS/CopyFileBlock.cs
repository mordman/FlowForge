using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-04 CopyFile: копирование файлов (root-jail хранилища, §4.1).</summary>
[Block("FS.CopyFile", "1.0.0", Category = "FS", DisplayName = "CopyFile (копирование)")]
public sealed class CopyFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FS.CopyFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "from": { "type": "string" },
            "to": { "type": "string" }
          },
          "required": ["from", "to"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var from = Engine.Interpolate(
            ctx.Config.Get<string>("from") ?? throw new InvalidOperationException("FS.CopyFile: config.from обязателен"),
            ectx);
        var to = Engine.Interpolate(
            ctx.Config.Get<string>("to") ?? throw new InvalidOperationException("FS.CopyFile: config.to обязателен"),
            ectx);
        await files.CopyAsync(from, to, ct);

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["from"] = from, ["to"] = to })],
        });
    }
}
