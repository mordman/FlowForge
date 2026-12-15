using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-06 DeleteFile: удаление — корзина (.trash/, по умолчанию) или безвозвратно (§4.1).</summary>
[Block("FS.DeleteFile", "1.0.0", Category = "FS", DisplayName = "DeleteFile (удаление)")]
public sealed class DeleteFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FS.DeleteFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string" },
            "mode": { "type": "string", "enum": ["trash", "permanent"], "default": "trash" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var path = Engine.Interpolate(
            ctx.Config.Get<string>("path") ?? throw new InvalidOperationException("FS.DeleteFile: config.path обязателен"),
            ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault()));
        var mode = ctx.Config.Get<string>("mode") ?? "trash";

        if (mode == "trash")
        {
            var trashed = ".trash/" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture)
                + "_" + Path.GetFileName(path);
            await files.CopyAsync(path, trashed, ct);
            await files.DeleteAsync(path, ct);
        }
        else
        {
            await files.DeleteAsync(path, ct);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["path"] = path, ["deleted"] = true, ["mode"] = mode })],
        });
    }
}
