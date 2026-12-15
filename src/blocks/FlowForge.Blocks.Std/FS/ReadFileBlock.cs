using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-01 ReadFile: чтение файла → binary (BinaryStore, §1.3) или текст (§4.1).</summary>
[Block("FS.ReadFile", "1.0.0", Category = "FS", DisplayName = "ReadFile (чтение файла)")]
public sealed class ReadFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FS.ReadFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь (выражение, от корня хранилища)" },
            "mode": { "type": "string", "enum": ["binary", "text"], "default": "binary" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var mode = ctx.Config.Get<string>("mode") ?? "binary";
        var items = new List<Item>();

        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var path = Engine.Interpolate(
                ctx.Config.Get<string>("path") ?? throw new InvalidOperationException("FS.ReadFile: config.path обязателен"),
                ExpressionBridge.Context(ctx, item));
            var fileName = Path.GetFileName(path);

            if (mode == "text")
            {
                await using var stream = await files.ReadAsync(path, ct);
                using var reader = new StreamReader(stream);
                var content = await reader.ReadToEndAsync(ct);
                items.Add(new Item(new JsonObject
                {
                    ["path"] = path,
                    ["fileName"] = fileName,
                    ["content"] = content,
                }));
            }
            else
            {
                await using var stream = await files.ReadAsync(path, ct);
                var reference = await ctx.Binary.PutAsync(stream, Mime.Of(fileName), ct);
                items.Add(new Item(new JsonObject
                {
                    ["path"] = path,
                    ["fileName"] = fileName,
                    ["mime"] = Mime.Of(fileName),
                    ["binaryRef"] = reference,
                })
                { BinaryRefs = [reference] });
            }
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
