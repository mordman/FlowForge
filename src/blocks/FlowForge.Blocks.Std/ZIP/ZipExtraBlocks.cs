using System.IO.Compression;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using ICSharpCode.SharpZipLib.Zip;

namespace FlowForge.Blocks.Std;

internal static class ZipReadAll
{
    public static async Task<byte[]> ReadAllBytesAsync(IFileStorage files, string path, CancellationToken ct)
    {
        await using var source = await files.ReadAsync(path, ct);
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}

/// <summary>ZIP-03 AddToZip: добавить/заменить файлы в архиве (создаёт архив)
/// (§4.4). Записи читаются из IFileStorage, архив — туда же.</summary>
[Block("ZIP.AddToZip", "1.0.0", Category = "ZIP", DisplayName = "AddToZip (добавить в архив)")]
public sealed class AddToZipBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ZIP.AddToZip";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "zipPath": { "type": "string", "title": "Архив (выражение)" },
            "entries": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "path": { "type": "string", "title": "Файл в хранилище (выражение)" },
                  "entryName": { "type": "string", "title": "Имя записи (по умолчанию — имя файла)" }
                },
                "required": ["path"]
              }
            }
          },
          "required": ["zipPath", "entries"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var zipPath = Engine.Interpolate(ctx.Config.Get<string>("zipPath")
            ?? throw new InvalidOperationException("ZIP.AddToZip: config.zipPath обязателен"), ectx);
        var entries = (ctx.Config.Get<JsonArray?>("entries") ?? []).Select(e => e!.AsObject()).ToList();
        if (entries.Count == 0)
            throw new InvalidOperationException("ZIP.AddToZip: config.entries пуст");

        using var buffer = new MemoryStream();
        if (await files.ExistsAsync(zipPath, ct))
            buffer.Write(await ZipReadAll.ReadAllBytesAsync(files, zipPath, ct));
        buffer.Position = 0;

        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var source = Engine.Interpolate((string?)entry["path"]
                    ?? throw new InvalidOperationException("ZIP.AddToZip: entry.path обязателен"), ectx);
                var entryName = (string?)entry["entryName"] ?? Path.GetFileName(source);
                var existing = archive.GetEntry(entryName);
                existing?.Delete();
                var created = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                await using var target = created.Open();
                var bytes = await ZipReadAll.ReadAllBytesAsync(files, source, ct);
                await target.WriteAsync(bytes, ct);
            }
        }
        buffer.Position = 0;
        await files.WriteAsync(zipPath, buffer, ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["zipPath"] = zipPath,
                ["entries"] = entries.Count,
            }),
        ]});
    }
}

/// <summary>ZIP-04 ZipPassword: архив с паролем AES-256 (§4.4, SharpZipLib
/// WinZip-AES). Пароль — из item-поля (кладут блоки секрета), не из DSL.
/// Roundtrip с паролем читается ZIP.ExtractZip-совместимым ридером SharpZipLib.</summary>
[Block("ZIP.ZipPassword", "1.0.0", Category = "ZIP", DisplayName = "ZipPassword (AES-256)")]
public sealed class ZipPasswordBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ZIP.ZipPassword";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "zipPath": { "type": "string", "title": "Архив (выражение)" },
            "password": { "type": "string", "title": "Пароль (выражение; в DSL — из $secrets/item)" },
            "sourcePath": { "type": "string", "title": "Файл для упаковки (выражение)" }
          },
          "required": ["zipPath", "password", "sourcePath"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var zipPath = Engine.Interpolate(ctx.Config.Get<string>("zipPath")
            ?? throw new InvalidOperationException("ZIP.ZipPassword: config.zipPath обязателен"), ectx);
        var password = Engine.Interpolate(ctx.Config.Get<string>("password")
            ?? throw new InvalidOperationException("ZIP.ZipPassword: config.password обязателен"), ectx);
        var sourcePath = Engine.Interpolate(ctx.Config.Get<string>("sourcePath")
            ?? throw new InvalidOperationException("ZIP.ZipPassword: config.sourcePath обязателен"), ectx);

        using var buffer = new MemoryStream();
        await using (var zipStream = new ZipOutputStream(buffer) { IsStreamOwner = false, Password = password })
        {
            var entry = new ZipEntry(Path.GetFileName(sourcePath)) { AESKeySize = 256 };
            zipStream.PutNextEntry(entry);
            var bytes = await ZipReadAll.ReadAllBytesAsync(files, sourcePath, ct);
            await zipStream.WriteAsync(bytes, ct);
            zipStream.CloseEntry();
        }
        buffer.Position = 0;
        await files.WriteAsync(zipPath, buffer, ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject
            {
                ["zipPath"] = zipPath,
                ["encryption"] = "AES-256",
                ["entry"] = Path.GetFileName(sourcePath),
            }),
        ]});
    }
}

/// <summary>ZIP-05 GzipCompress: сжатие файла в .gz (§4.4).</summary>
[Block("ZIP.GzipCompress", "1.0.0", Category = "ZIP", DisplayName = "GzipCompress (gzip)")]
public sealed class GzipCompressBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ZIP.GzipCompress";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": { "path": { "type": "string", "title": "Файл (выражение)" } },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("ZIP.GzipCompress: config.path обязателен"), ectx);

        using var target = new MemoryStream();
        var bytes = await ZipReadAll.ReadAllBytesAsync(files, path, ct);
        await using (var gzip = new GZipStream(target, CompressionLevel.Optimal, leaveOpen: true))
            await gzip.WriteAsync(bytes, ct);
        target.Position = 0;
        await files.WriteAsync(path + ".gz", target, ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["path"] = path, ["gzPath"] = path + ".gz" }),
        ]});
    }
}

/// <summary>ZIP-06 GzipDecompress: распаковка .gz (§4.4).</summary>
[Block("ZIP.GzipDecompress", "1.0.0", Category = "ZIP", DisplayName = "GzipDecompress (gunzip)")]
public sealed class GzipDecompressBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ZIP.GzipDecompress";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": ".gz-файл (выражение)" },
            "toPath": { "type": "string", "title": "Куда (по умолчанию без .gz)" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("ZIP.GzipDecompress: config.path обязателен"), ectx);
        var toPath = Engine.Interpolate(
            ctx.Config.Get<string>("toPath")
                ?? (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path + ".out"),
            ectx);

        using var target = new MemoryStream();
        var bytes = await ZipReadAll.ReadAllBytesAsync(files, path, ct);
        using (var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
            await gzip.CopyToAsync(target);
        target.Position = 0;
        await files.WriteAsync(toPath, target, ct);

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] =
        [
            new Item(new JsonObject { ["path"] = path, ["toPath"] = toPath }),
        ]});
    }
}
