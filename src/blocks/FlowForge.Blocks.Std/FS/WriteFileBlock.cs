using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-02 WriteFile: запись файла из текста (expr) или binary (ссылка в поле item) (§4.1).</summary>
[Block("FS.WriteFile", "1.0.0", Category = "FS", DisplayName = "WriteFile (запись файла)")]
public sealed class WriteFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "FS.WriteFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь (выражение)" },
            "content": { "type": "string", "title": "Текст (выражение)" },
            "fromField": { "type": "string", "title": "Поле item с binaryRef (режим binary)" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var path = Engine.Interpolate(
            ctx.Config.Get<string>("path") ?? throw new InvalidOperationException("FS.WriteFile: config.path обязателен"),
            ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault()));
        var fromField = ctx.Config.Get<string>("fromField");

        long size;
        if (fromField is not null)
        {
            var reference = ctx.Input.Items.FirstOrDefault()?.Json[fromField]?.ToString()
                ?? throw new InvalidOperationException($"FS.WriteFile: поле '{fromField}' пусто");
            await using var content = await ctx.Binary.GetAsync(reference, ct);
            using var target = new MemoryStream();
            await content.CopyToAsync(target, ct);
            target.Position = 0;
            await files.WriteAsync(path, target, ct);
            size = target.Length;
        }
        else
        {
            var text = Engine.Interpolate(
                ctx.Config.Get<string>("content") ?? string.Empty,
                ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault()));
            var bytes = Encoding.UTF8.GetBytes(text);
            await files.WriteAsync(path, new MemoryStream(bytes), ct);
            size = bytes.Length;
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["path"] = path, ["size"] = size })],
        });
    }
}
