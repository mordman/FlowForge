using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using FlowForge.Expressions;
using FlowForge.Storage;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.1b — FS 7 + ZIP 4 на LocalFileStorage (root-jail §13).</summary>
public sealed class FsZipExtraBlocksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ff-fs-{Guid.NewGuid():N}");
    private readonly IFileStorage _files;

    public FsZipExtraBlocksTests()
    {
        Directory.CreateDirectory(_root);
        _files = new LocalFileStorage(new StorageOptions { FilesRoot = _root });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private async Task<string> PutAsync(string path, string content)
    {
        await _files.WriteAsync(path, new MemoryStream(Encoding.UTF8.GetBytes(content)), CancellationToken.None);
        return path;
    }

    private BlockContext Ctx(JsonObject config, VariableScope? vars = null)
        => TestBlocks.Ctx(config, vars: vars);   // IFileStorage — в конструктор блоков

    [Fact]
    public async Task AppendFile_appends_and_reports_size()
    {
        await PutAsync("log/notes.txt", "первая");
        var result = await new AppendFileBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "log/notes.txt", ["content"] = "-вторая" }),
            CancellationToken.None);

        var info = result.Ports["main"].Single().Json;
        Assert.Equal(25, (long)info["sizeBytes"]!);   // «первая» (12Б) + «-вторая» (13Б)
        var text = await ReadTextAsync("log/notes.txt");
        Assert.Equal("первая-вторая", text);
    }

    [Fact]
    public async Task MoveFile_renames_and_missing_fails()
    {
        await PutAsync("a/x.txt", "данные");
        var result = await new MoveFileBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["from"] = "a/x.txt", ["to"] = "b/y.txt" }), CancellationToken.None);
        Assert.True((bool)result.Ports["main"].Single().Json["moved"]!);
        Assert.False(await _files.ExistsAsync("a/x.txt", CancellationToken.None));
        Assert.Equal("данные", await ReadTextAsync("b/y.txt"));

        await Assert.ThrowsAsync<FileNotFoundException>(() => new MoveFileBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["from"] = "нет.txt", ["to"] = "z.txt" }), CancellationToken.None));
    }

    [Fact]
    public async Task FileExists_routes_found_and_missing()
    {
        await PutAsync("exists.txt", "ok");
        var found = await new FileExistsBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "exists.txt" }), CancellationToken.None);
        Assert.Single(found.Ports["found"]);
        Assert.Empty(found.Ports["missing"]);
        Assert.True((bool)found.Ports["found"].Single().Json["exists"]!);

        var missing = await new FileExistsBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "нет.txt" }), CancellationToken.None);
        Assert.Empty(missing.Ports["found"]);
        Assert.Single(missing.Ports["missing"]);
    }

    [Fact]
    public async Task Folders_create_and_delete()
    {
        var created = await new CreateFolderBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "deep/nested/dir" }), CancellationToken.None);
        Assert.True((bool)created.Ports["main"].Single().Json["created"]!);
        Assert.True(Directory.Exists(Path.Combine(_root, "deep/nested/dir")));

        await PutAsync("deep/nested/dir/file.txt", "x");
        await Assert.ThrowsAsync<IOException>(() => new DeleteFolderBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "deep" }), CancellationToken.None));   // непустая без recursive

        var deleted = await new DeleteFolderBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "deep", ["recursive"] = true }), CancellationToken.None);
        Assert.True((bool)deleted.Ports["main"].Single().Json["deleted"]!);
        Assert.False(Directory.Exists(Path.Combine(_root, "deep")));
    }

    [Fact]
    public async Task FileInfo_returns_size_mime_hash()
    {
        await PutAsync("reports/итог.csv", "a,b\n1,2\n");
        var result = await new FileInfoBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "reports/итог.csv" }), CancellationToken.None);

        var info = result.Ports["main"].Single().Json;
        Assert.Equal(8, (long)info["sizeBytes"]!);
        Assert.Equal("text/plain", (string?)info["mimeType"]!);
        Assert.Equal(64, ((string?)info["sha256"]!).Length);
        Assert.Equal("итог.csv", (string?)info["fileName"]!);
    }

    [Fact]
    public async Task WatchFolder_detects_created_changed_deleted()
    {
        var vars = new VariableScope();
        var config = new JsonObject { ["folder"] = "watch", ["mask"] = "*.txt" };

        await PutAsync("watch/keep.bin", "бинарный");
        await PutAsync("watch/new.txt", "текст 1");

        // первый опрос: только new.txt (маска) → created
        var first = await new WatchFolderBlock(_files).ExecuteAsync(Ctx(config, vars), CancellationToken.None);
        var types1 = first.Ports["main"].Select(i => ((string?)i.Json["type"]!, (string?)i.Json["path"]!)).ToList();
        Assert.Equal([("created", "watch/new.txt")], types1);

        // изменения: добавить файл, изменить существующий, удалить
        await PutAsync("watch/added.txt", "ещё");
        await PutAsync("watch/new.txt", "текст 2 — длиннее");
        await _files.DeleteAsync("watch/keep.bin", CancellationToken.None);
        await PutAsync("watch/keep2.bin", "з");
        var second = await new WatchFolderBlock(_files).ExecuteAsync(Ctx(config, vars), CancellationToken.None);
        var types2 = second.Ports["main"]
            .Select(i => ((string?)i.Json["type"]!, (string?)i.Json["path"]!)).ToList();
        Assert.Contains(("created", "watch/added.txt"), types2);
        Assert.Contains(("changed", "watch/new.txt"), types2);
        // keep.bin не в выдаче (не под маской, deleted фильтруется по прошлому снимку —
        // маска применялась и в снимке, поэтому его удаление НЕ детектируется — задокументировано)
        Assert.DoesNotContain(types2, t => t.Item2 == "watch/keep.bin");

        // третий опрос без изменений — пусто
        var third = await new WatchFolderBlock(_files).ExecuteAsync(Ctx(config, vars), CancellationToken.None);
        Assert.Empty(third.Ports["main"]);
    }

    [Fact]
    public async Task AddToZip_adds_and_updates_entries()
    {
        await PutAsync("src/a.txt", "первый");
        var block = new AddToZipBlock(_files);
        var result = await block.ExecuteAsync(Ctx(new JsonObject
        {
            ["zipPath"] = "out/archive.zip",
            ["entries"] = new JsonArray(
                new JsonObject { ["path"] = "src/a.txt", ["entryName"] = "a.txt" }),
        }), CancellationToken.None);
        Assert.Equal(1, (int)result.Ports["main"].Single().Json["entries"]!);

        // обновить + добавить вторую запись
        await PutAsync("src/a.txt", "первый-обновлённый");
        await block.ExecuteAsync(Ctx(new JsonObject
        {
            ["zipPath"] = "out/archive.zip",
            ["entries"] = new JsonArray(
                new JsonObject { ["path"] = "src/a.txt", ["entryName"] = "a.txt" },
                new JsonObject { ["path"] = "src/a.txt", ["entryName"] = "b/копия.txt" }),
        }), CancellationToken.None);

        using var archiveStream = new MemoryStream(await ZipReadAll.ReadAllBytesAsync(
            _files, "out/archive.zip", CancellationToken.None));
        using var archive = new System.IO.Compression.ZipArchive(archiveStream);
        Assert.Equal(["a.txt", "b/копия.txt"], archive.Entries.Select(e => e.FullName).OrderBy(n => n).ToList());
        using var reader = new StreamReader(archive.GetEntry("a.txt")!.Open());
        Assert.Equal("первый-обновлённый", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task ZipPassword_roundtrip_with_aes256()
    {
        await PutAsync("secret/data.txt", "секретные данные");
        var created = await new ZipPasswordBlock(_files).ExecuteAsync(Ctx(new JsonObject
        {
            ["zipPath"] = "out/protected.zip",
            ["password"] = "pass-2026",
            ["sourcePath"] = "secret/data.txt",
        }), CancellationToken.None);
        Assert.Equal("AES-256", (string?)created.Ports["main"].Single().Json["encryption"]!);

        // чтение с верным паролем: AES-записи (метод 99) читаются ZipFile, не ZipInputStream
        string decrypted;
        {
            var bytes = await ZipReadAll.ReadAllBytesAsync(_files, "out/protected.zip", CancellationToken.None);
            using var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(new MemoryStream(bytes))
            { Password = "pass-2026" };
            var entry = zip.GetEntry("data.txt");
            Assert.NotNull(entry);
            using var reader = new StreamReader(zip.GetInputStream(entry));
            decrypted = await reader.ReadToEndAsync();
        }
        Assert.Equal("секретные данные", decrypted);

        // неверный пароль — ошибка распаковки
        {
            var bytes = await ZipReadAll.ReadAllBytesAsync(_files, "out/protected.zip", CancellationToken.None);
            using var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(new MemoryStream(bytes))
            { Password = "не-тот" };
            var entry = zip.GetEntry("data.txt");
            Assert.NotNull(entry);
            // дешифрация стартует в GetInputStream — исключение должно быть внутри лямбды
            await Assert.ThrowsAnyAsync<Exception>(() =>
            {
                using var reader = new StreamReader(zip.GetInputStream(entry!));
                return reader.ReadToEndAsync();
            });
        }
    }

    [Fact]
    public async Task Gzip_compress_and_decompress_roundtrip()
    {
        await PutAsync("data/blobs.json", "{\"числа\":[1,2,3,4,5]}");

        await new GzipCompressBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "data/blobs.json" }), CancellationToken.None);
        Assert.True(await _files.ExistsAsync("data/blobs.json.gz", CancellationToken.None));

        var result = await new GzipDecompressBlock(_files).ExecuteAsync(
            Ctx(new JsonObject { ["path"] = "data/blobs.json.gz" }), CancellationToken.None);
        Assert.Equal("data/blobs.json", (string?)result.Ports["main"].Single().Json["toPath"]!);
        Assert.Equal("{\"числа\":[1,2,3,4,5]}", await ReadTextAsync("data/blobs.json"));
    }

    private async Task<string> ReadTextAsync(string path)
    {
        using var reader = new StreamReader(await _files.ReadAsync(path, CancellationToken.None));
        return await reader.ReadToEndAsync();
    }
}
