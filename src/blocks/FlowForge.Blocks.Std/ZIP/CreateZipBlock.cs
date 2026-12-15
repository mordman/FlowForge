using System.IO.Compression;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ZIP-01 CreateZip: архив из папки/файла, опциональная маска (§4.2).</summary>
[Block("ZIP.CreateZip", "1.0.0", Category = "ZIP", DisplayName = "CreateZip (архив)")]
public sealed class CreateZipBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ZIP.CreateZip";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "source": { "type": "string", "title": "Папка или файл" },
            "mask": { "type": "string", "title": "Glob-маска (папка)" },
            "target": { "type": "string", "title": "Путь архива" }
          },
          "required": ["source", "target"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var source = Engine.Interpolate(
            ctx.Config.Get<string>("source") ?? throw new InvalidOperationException("ZIP.CreateZip: config.source обязателен"),
            ectx);
        var mask = ctx.Config.Get<string>("mask");
        var target = Engine.Interpolate(
            ctx.Config.Get<string>("target") ?? throw new InvalidOperationException("ZIP.CreateZip: config.target обязателен"),
            ectx);

        var entries = (await files.ListAsync(source, mask, recursive: true, ct))
            .Where(e => e.Path != target)
            .ToList();

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var zipEntry = archive.CreateEntry(entry.Path, CompressionLevel.Optimal);
                await using var targetStream = zipEntry.Open();
                await using var sourceStream = await files.ReadAsync(entry.Path, ct);
                await sourceStream.CopyToAsync(targetStream, ct);
            }
        }

        buffer.Position = 0;
        await files.WriteAsync(target, buffer, ct);
        var size = buffer.Length;

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["path"] = target,
                ["size"] = size,
                ["entries"] = entries.Count,
            })],
        });
    }
}
