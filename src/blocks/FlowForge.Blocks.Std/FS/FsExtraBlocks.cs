using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>FS-03 AppendFile: дозапись в конец (expr/литерал) (§4.1).</summary>
[Block("FS.AppendFile", "1.0.0", Category = "FS", DisplayName = "AppendFile (дозапись)")]
public sealed class AppendFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.AppendFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь (выражение)" },
            "content": { "type": "string", "title": "Дописываемое (выражение)" }
          },
          "required": ["path", "content"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("FS.AppendFile: config.path обязателен"), ectx);
        var content = Engine.Interpolate(ctx.Config.Get<string>("content")
            ?? throw new InvalidOperationException("FS.AppendFile: config.content обязателен"), ectx);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await files.AppendAsync(path, stream, ct);
        var info = await files.InfoAsync(path, ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["path"] = path,
                ["sizeBytes"] = info?.Size,
                ["modifiedAt"] = info?.ModifiedAt,
            }),
        ]});
    }
}

/// <summary>FS-05 MoveFile: перемещение/переименование (§4.1).</summary>
[Block("FS.MoveFile", "1.0.0", Category = "FS", DisplayName = "MoveFile (перемещение)")]
public sealed class MoveFileBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.MoveFile";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "from": { "type": "string", "title": "Откуда (выражение)" },
            "to": { "type": "string", "title": "Куда (выражение)" }
          },
          "required": ["from", "to"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var from = Engine.Interpolate(ctx.Config.Get<string>("from")
            ?? throw new InvalidOperationException("FS.MoveFile: config.from обязателен"), ectx);
        var to = Engine.Interpolate(ctx.Config.Get<string>("to")
            ?? throw new InvalidOperationException("FS.MoveFile: config.to обязателен"), ectx);

        await files.MoveAsync(from, to, ct);
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["from"] = from, ["to"] = to, ["moved"] = true }),
        ]});
    }
}

/// <summary>FS-07 FileExists: ветвление found/missing (§4.1).</summary>
[Block("FS.FileExists", "1.0.0", Category = "FS", DisplayName = "FileExists (проверка)")]
public sealed class FileExistsBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.FileExists";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": { "path": { "type": "string", "title": "Путь (выражение)" } },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("FS.FileExists: config.path обязателен"), ectx);
        var info = await files.InfoAsync(path, ct);

        var receipt = new JsonObject { ["path"] = path, ["exists"] = info is not null };
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["found"] = info is null ? [] : [new Item(receipt.With("sizeBytes", info.Size))],
            ["missing"] = info is null ? [new Item(receipt)] : [],
        });
    }
}

/// <summary>FS-09 CreateFolder: создание каталога (§4.1).</summary>
[Block("FS.CreateFolder", "1.0.0", Category = "FS", DisplayName = "CreateFolder (каталог)")]
public sealed class CreateFolderBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.CreateFolder";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": { "path": { "type": "string", "title": "Каталог (выражение)" } },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("FS.CreateFolder: config.path обязателен"), ectx);
        await files.CreateFolderAsync(path, ct);
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["path"] = path, ["created"] = true }),
        ]});
    }
}

/// <summary>FS-10 DeleteFolder: удаление каталога (recursive) (§4.1).</summary>
[Block("FS.DeleteFolder", "1.0.0", Category = "FS", DisplayName = "DeleteFolder (удаление каталога)")]
public sealed class DeleteFolderBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.DeleteFolder";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Каталог (выражение)" },
            "recursive": { "type": "boolean", "default": false, "title": "С содержимым" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("FS.DeleteFolder: config.path обязателен"), ectx);
        await files.DeleteFolderAsync(path, ctx.Config.Get<bool?>("recursive") ?? false, ct);
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["path"] = path, ["deleted"] = true }),
        ]});
    }
}

/// <summary>FS-11 FileInfo: размер, MIME, SHA-256, даты (§4.1).</summary>
[Block("FS.FileInfo", "1.0.0", Category = "FS", DisplayName = "FileInfo (метаданные)")]
public sealed class FileInfoBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.FileInfo";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь (выражение)" },
            "withHash": { "type": "boolean", "default": true, "title": "Считать SHA-256" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("FS.FileInfo: config.path обязателен"), ectx);
        var info = await files.InfoAsync(path, ct)
            ?? throw new FileNotFoundException($"FS.FileInfo: файл не найден: {path}", path);

        var json = new JsonObject
        {
            ["path"] = path,
            ["fileName"] = info.FileName,
            ["sizeBytes"] = info.Size,
            ["mimeType"] = MimeByExtension(info.FileName),
            ["modifiedAt"] = info.ModifiedAt,
        };
        if (ctx.Config.Get<bool?>("withHash") ?? true)
        {
            await using var stream = await files.ReadAsync(path, ct);
            json["sha256"] = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct))
                .ToLowerInvariant();
        }
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = [new Item(json)] });
    }

    internal static string MimeByExtension(string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".txt" or ".csv" or ".log" => "text/plain",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".zip" => "application/zip",
            ".gz" => "application/gzip",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".html" or ".htm" => "text/html",
            _ => "application/octet-stream",
        };
    }
}

/// <summary>FS-12 WatchFolder (§4.1): poll-триггер — снимок папки + diff с
/// прошлым опросом (created/changed/deleted); состояние — VariableScope
/// (workflow), поэтому поллинг Scheduler-ом переживает runs.</summary>
[Block("FS.WatchFolder", "1.0.0", Category = "FS", DisplayName = "WatchFolder (наблюдение)")]
public sealed class WatchFolderBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "FS.WatchFolder";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "folder": { "type": "string", "title": "Каталог (выражение)" },
            "mask": { "type": "string", "title": "Glob-маска (* и ?)" },
            "recursive": { "type": "boolean", "default": false }
          },
          "required": ["folder"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var folder = Engine.Interpolate(ctx.Config.Get<string>("folder")
            ?? throw new InvalidOperationException("FS.WatchFolder: config.folder обязателен"), ectx);
        var mask = ctx.Config.Get<string>("mask");
        var recursive = ctx.Config.Get<bool?>("recursive") ?? false;

        var current = (await files.ListAsync(folder, mask, recursive, ct))
            .ToDictionary(e => e.Path, StringComparer.Ordinal);

        var stateKey = $"__watch.{ctx.BlockId}";
        var previous = ctx.Vars.TryGet(stateKey, out var state) && state is JsonArray array
            ? array.Where(n => n is JsonObject)
                .ToDictionary(n => (string?)n!["path"]!, n => (n!["size"]?.ToString(), n["modifiedAt"]?.ToString()), StringComparer.Ordinal)
            : null;

        List<Item> events;
        if (previous is null)
        {
            // первый опрос: все найденные — created (поллинг, n8n-семантика)
            events = current.Values
                .Select(e => new Item(new JsonObject
                {
                    ["type"] = "created",
                    ["path"] = e.Path,
                    ["sizeBytes"] = e.Size,
                })).ToList();
        }
        else
        {
            events =
            [
                .. current.Values
                    .Where(e => !previous.ContainsKey(e.Path))
                    .Select(e => new Item(new JsonObject
                    {
                        ["type"] = "created",
                        ["path"] = e.Path,
                        ["sizeBytes"] = e.Size,
                    })),
                .. current.Values
                    .Where(e => previous.TryGetValue(e.Path, out var p)
                                 && (p.Item1 != e.Size.ToString() || p.Item2 != e.ModifiedAt.ToString("O")))
                    .Select(e => new Item(new JsonObject
                    {
                        ["type"] = "changed",
                        ["path"] = e.Path,
                        ["sizeBytes"] = e.Size,
                    })),
                .. previous.Keys
                    .Where(p => !current.ContainsKey(p))
                    .Select(p => new Item(new JsonObject { ["type"] = "deleted", ["path"] = p })),
            ];
        }

        var snapshot = new JsonArray(
            [.. current.Values.Select(e => (System.Text.Json.Nodes.JsonNode?)new JsonObject
            {
                ["path"] = e.Path,
                ["size"] = e.Size,
                ["modifiedAt"] = e.ModifiedAt.ToString("O"),
            })]);
        ctx.Vars.Set(stateKey, snapshot, "workflow");

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = events });
    }
}

internal static class JsonObjectWithExtension
{
    public static JsonObject With(this JsonObject json, string key, JsonNode? value)
    {
        json[key] = value;
        return json;
    }
}
