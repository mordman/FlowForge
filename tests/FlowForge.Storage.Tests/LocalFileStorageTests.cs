using FlowForge.Storage;
using Xunit;

namespace FlowForge.Storage.Tests;

/// <summary>LocalFileStorage (§4.1): roundtrip, маски, root-jail.</summary>
public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff-lfs-" + Guid.NewGuid().ToString("N"));
    private readonly LocalFileStorage _files;

    public LocalFileStorageTests()
    {
        Directory.CreateDirectory(_root);
        _files = new LocalFileStorage(new StorageOptions { FilesRoot = _root });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private async Task<string> Write(string path, string content)
    {
        await _files.WriteAsync(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), CancellationToken.None);
        return content;
    }

    [Fact]
    public async Task Write_read_roundtrip()
    {
        await Write("a/hello.txt", "привет, мир");

        await using var stream = await _files.ReadAsync("a/hello.txt", CancellationToken.None);
        using var reader = new StreamReader(stream);
        Assert.Equal("привет, мир", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task List_mask_and_recursive()
    {
        await Write("a/1.csv", "x");
        await Write("a/2.txt", "x");
        await Write("a/b/3.csv", "x");

        var csv = await _files.ListAsync("", "*.csv", recursive: true, CancellationToken.None);
        Assert.Equal(new[] { "a/1.csv", "a/b/3.csv" }, csv.Select(e => e.Path).ToArray());

        var top = await _files.ListAsync("a", null, recursive: false, CancellationToken.None);
        Assert.Equal(new[] { "a/1.csv", "a/2.txt" }, top.Select(e => e.Path).ToArray());
    }

    [Fact]
    public async Task Root_jail_blocks_escape()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _files.ReadAsync("../../outside.txt", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _files.WriteAsync("/../escape.txt", new MemoryStream(), CancellationToken.None));
    }

    [Fact]
    public async Task Copy_delete_and_exists()
    {
        await Write("a.txt", "one");

        await _files.CopyAsync("a.txt", "b/copy.txt", CancellationToken.None);
        Assert.True(await _files.ExistsAsync("b/copy.txt", CancellationToken.None));

        await _files.DeleteAsync("a.txt", CancellationToken.None);
        Assert.False(await _files.ExistsAsync("a.txt", CancellationToken.None));
    }

    [Fact]
    public async Task Missing_read_throws()
        => await Assert.ThrowsAsync<FileNotFoundException>(
            () => _files.ReadAsync("no-such.txt", CancellationToken.None));
}
