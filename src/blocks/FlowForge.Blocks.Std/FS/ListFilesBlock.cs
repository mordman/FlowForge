using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-08 ListFiles: список по маске (glob), рекурсия; путь — от корня хранилища (§4.1).</summary>
[Block("FS.ListFiles", "1.0.0", Category = "FS", DisplayName = "ListFiles (список)")]
public sealed class ListFilesBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FS.ListFiles";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "folder": { "type": "string", "default": "", "title": "Папка от корня" },
            "mask": { "type": "string", "title": "Glob-маска имени, напр. *.csv" },
            "recursive": { "type": "boolean", "default": false }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var folder = Engine.Interpolate(ctx.Config.Get<string>("folder") ?? "", ectx);
        var mask = ctx.Config.Get<string>("mask");
        var recursive = ctx.Config.Get<bool?>("recursive") ?? false;

        var entries = await files.ListAsync(folder, mask, recursive, ct);
        var items = new List<Item>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            items.Add(new Item(new JsonObject
            {
                ["path"] = entry.Path,
                ["fileName"] = entry.FileName,
                ["size"] = entry.Size,
                ["modifiedAt"] = entry.ModifiedAt.ToString("O"),
            }));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
