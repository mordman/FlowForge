using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks.Std;
using FlowForge.Storage;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>FS-01/02/04/06/08 и ZIP-01/02 через реальное LocalFileStorage + FsBinaryStore (§4.1/4.2).</summary>
public sealed class FsZipBlocksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff-m12-" + Guid.NewGuid().ToString("N"));
    private readonly StorageOptions _options;
    private readonly LocalFileStorage _files;
    private readonly FsBinaryStore _binaries;

    public FsZipBlocksTests()
    {
        Directory.CreateDirectory(_root);
        _options = new StorageOptions { FilesRoot = _root, BinaryRoot = _root + "-bin" };
        _files = new LocalFileStorage(_options);
        _binaries = new FsBinaryStore(_options);
    }

    public void Dispose()
    {
        foreach (var dir in new[] { _root, _root + "-bin" })
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private Task Seed(string path, string content)
        => _files.WriteAsync(path, new MemoryStream(Encoding.UTF8.GetBytes(content)), CancellationToken.None);

    private static async Task<string> ReadText(Stream stream)
    {
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private BlockContext Ctx(JsonObject? config, IReadOnlyList<Item>? items = null)
        => TestBlocks.Ctx(config, items, binary: _binaries.AsPort());

    [Fact]
    public async Task ReadFile_text_mode()
    {
        await Seed("docs/a.txt", "текст файла");
        var block = new ReadFileBlock(_files);

        var result = await block.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "docs/a.txt", "mode": "text" }"""), TestBlocks.Items("""{ "x": 1 }""")),
            CancellationToken.None);

        var items = TestBlocks.Output(result);
        Assert.Single(items);
        Assert.Equal("текст файла", items[0].Json["content"]!.ToString());
        Assert.Equal("a.txt", items[0].Json["fileName"]!.ToString());
    }

    [Fact]
    public async Task ReadFile_binary_mode_puts_to_binary_store()
    {
        await Seed("docs/a.csv", "a;b\n1;2");
        var block = new ReadFileBlock(_files);

        var result = await block.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "docs/a.csv" }"""), TestBlocks.Items("""{ "x": 1 }""")),
            CancellationToken.None);

        var items = TestBlocks.Output(result);
        Assert.Single(items);
        var reference = items[0].Json["binaryRef"]!.ToString();
        Assert.StartsWith("sha256:", reference);
        Assert.Equal("text/csv", items[0].Json["mime"]!.ToString());
        Assert.Equal(reference, Assert.Single(items[0].BinaryRefs));
        Assert.Equal("a;b\n1;2", await ReadText(await _binaries.GetAsync(reference, CancellationToken.None)));
    }

    [Fact]
    public async Task ReadFile_missing_file_throws()
    {
        var block = new ReadFileBlock(_files);
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => block.ExecuteAsync(
                Ctx(TestBlocks.Json("""{ "path": "no.txt" }"""), TestBlocks.Items("""{ "x": 1 }""")),
                CancellationToken.None));
    }

    [Fact]
    public async Task WriteFile_text_and_binary()
    {
        var block = new WriteFileBlock(_files);

        var textResult = await block.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "out/hello.txt", "content": "Привет {{ $json.name }}" }"""),
                TestBlocks.Items("""{ "name": "Ada" }""")),
            CancellationToken.None);
        Assert.Equal("Привет Ada", await ReadText(await _files.ReadAsync("out/hello.txt", CancellationToken.None)));

        var reference = await _binaries.PutAsync(
            new MemoryStream(Encoding.UTF8.GetBytes("bin-data")), null, CancellationToken.None);
        var binaryResult = await block.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "out/data.bin", "fromField": "binaryRef" }"""),
                TestBlocks.Items($$"""{ "binaryRef": "{{ reference }}" }""")),
            CancellationToken.None);
        Assert.Single(TestBlocks.Output(binaryResult));
        await using var stream = await _files.ReadAsync("out/data.bin", CancellationToken.None);
        using var reader = new StreamReader(stream);
        Assert.Equal("bin-data", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Copy_delete_trash_and_permanent()
    {
        await Seed("a/src.txt", "s");
        var copy = new CopyFileBlock(_files);
        var del = new DeleteFileBlock(_files);

        await copy.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "from": "a/src.txt", "to": "a/dst.txt" }""")), CancellationToken.None);
        Assert.True(await _files.ExistsAsync("a/dst.txt", CancellationToken.None));

        await del.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "a/dst.txt", "mode": "trash" }""")), CancellationToken.None);
        Assert.False(await _files.ExistsAsync("a/dst.txt", CancellationToken.None));
        var trash = await _files.ListAsync(".trash", null, false, CancellationToken.None);
        Assert.Single(trash);

        await del.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "path": "a/src.txt", "mode": "permanent" }""")), CancellationToken.None);
        Assert.False(await _files.ExistsAsync("a/src.txt", CancellationToken.None));
    }

    [Fact]
    public async Task ListFiles_mask_and_recursive()
    {
        await Seed("a/1.csv", "x");
        await Seed("a/2.txt", "x");
        await Seed("a/b/3.csv", "x");
        var block = new ListFilesBlock(_files);

        var result = await block.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "folder": "a", "mask": "*.csv", "recursive": true }""")), CancellationToken.None);

        var paths = TestBlocks.Output(result).Select(i => i.Json["path"]!.ToString()).ToList();
        Assert.Equal(new[] { "a/1.csv", "a/b/3.csv" }, paths.ToArray());
    }

    [Fact]
    public async Task CreateZip_ExtractZip_roundtrip()
    {
        await Seed("docs/a.txt", "alpha");
        await Seed("docs/sub/b.txt", "beta");
        var create = new CreateZipBlock(_files);
        var extract = new ExtractZipBlock(_files);

        var zip = await create.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "source": "docs", "target": "out/docs.zip" }""")), CancellationToken.None);
        var zipInfo = TestBlocks.Output(zip)[0];
        Assert.Equal(2, (int)zipInfo.Json["entries"]!);
        Assert.True(await _files.ExistsAsync("out/docs.zip", CancellationToken.None));

        await extract.ExecuteAsync(
            Ctx(TestBlocks.Json("""{ "source": "out/docs.zip", "target": "unzipped" }""")), CancellationToken.None);

        Assert.Equal("alpha", await ReadText(await _files.ReadAsync("unzipped/docs/a.txt", CancellationToken.None)));
        Assert.Equal("beta", await ReadText(await _files.ReadAsync("unzipped/docs/sub/b.txt", CancellationToken.None)));
    }
}
