using FlowForge.Storage;
using Xunit;

namespace FlowForge.Storage.Tests;

/// <summary>FsBinaryStore (§1.3): дедуп sha256, refCount, TTL-GC.</summary>
public sealed class FsBinaryStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ff-bin-" + Guid.NewGuid().ToString("N"));
    private readonly FsBinaryStore _store;

    public FsBinaryStoreTests()
    {
        Directory.CreateDirectory(_root);
        _store = new FsBinaryStore(new StorageOptions { BinaryRoot = _root });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static MemoryStream Payload(string text)
        => new(System.Text.Encoding.UTF8.GetBytes(text));

    private static async Task<string> ReadAll(Stream stream)
    {
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task Put_get_roundtrip()
    {
        var reference = await _store.PutAsync(Payload("payload-1"), "text/plain", CancellationToken.None);

        Assert.StartsWith("sha256:", reference);
        Assert.Equal("payload-1", await ReadAll(await _store.GetAsync(reference, CancellationToken.None)));
    }

    [Fact]
    public async Task Same_content_dedups_to_same_reference()
    {
        var first = await _store.PutAsync(Payload("same"), null, CancellationToken.None);
        var second = await _store.PutAsync(Payload("same"), null, CancellationToken.None);

        Assert.Equal(first, second);
        await _store.DeleteAsync(first, CancellationToken.None);   // refCount 2 → 1
        Assert.Equal("same", await ReadAll(await _store.GetAsync(second, CancellationToken.None)));
    }

    [Fact]
    public async Task Gc_removes_only_expired_zero_refs()
    {
        var live = await _store.PutAsync(Payload("live"), null, CancellationToken.None);
        await _store.DeleteAsync(live, CancellationToken.None);    // refCount 0, TTL не истёк

        Assert.Equal(0, await _store.CollectGarbageAsync(CancellationToken.None));
        Assert.Equal("live", await ReadAll(await _store.GetAsync(live, CancellationToken.None)));
    }

    [Fact]
    public async Task Gc_collects_expired_blobs()
    {
        var expired = new FsBinaryStore(new StorageOptions
        {
            BinaryRoot = _root + "-expired",
            BinaryTtl = TimeSpan.FromSeconds(-1),                 // TTL уже истёк
        });
        var reference = await expired.PutAsync(Payload("old"), null, CancellationToken.None);
        await expired.DeleteAsync(reference, CancellationToken.None);

        Assert.Equal(1, await expired.CollectGarbageAsync(CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => expired.GetAsync(reference, CancellationToken.None));
        try { Directory.Delete(_root + "-expired", true); } catch (IOException) { }
    }

    [Fact]
    public async Task Invalid_reference_throws()
        => await Assert.ThrowsAsync<InvalidOperationException>(
            () => _store.GetAsync("not-a-ref", CancellationToken.None));
}
