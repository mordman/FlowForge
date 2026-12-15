using System.IO.Compression;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ZIP-02 ExtractZip: распаковка в папку (§4.2).</summary>
[Block("ZIP.ExtractZip", "1.0.0", Category = "ZIP", DisplayName = "ExtractZip (распаковка)")]
public sealed class ExtractZipBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ZIP.ExtractZip";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "source": { "type": "string", "title": "Путь к архиву" },
            "target": { "type": "string", "title": "Папка назначения" }
          },
          "required": ["source", "target"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var source = Engine.Interpolate(
            ctx.Config.Get<string>("source") ?? throw new InvalidOperationException("ZIP.ExtractZip: config.source обязателен"),
            ectx);
        var target = Engine.Interpolate(
            ctx.Config.Get<string>("target") ?? throw new InvalidOperationException("ZIP.ExtractZip: config.target обязателен"),
            ectx);

        await using var archiveStream = await files.ReadAsync(source, ct);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(entry.Name)) continue;
            await using var entryStream = entry.Open();
            await files.WriteAsync(target + "/" + entry.FullName, entryStream, ct);
            count++;
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["folder"] = target, ["files"] = count })],
        });
    }
}
