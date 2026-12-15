using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;

namespace FlowForge.Storage;

/// <summary>Метаданные блоба (§1.3): рядом с блобом, .meta.json.</summary>
public sealed record BinaryMeta(
    int RefCount,
    string? ContentType,
    long Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// BinaryStore на локальной ФС (§1.3, basic M1.2): content-addressable по sha256,
/// refCount, TTL-GC (CollectGarbage при refCount=0 после истечения TTL).
/// Дедупликация по sha256; в базовой версии — глобальная (per-tenant изоляция и S3 — сервис BinaryStore в M1.3).
/// Ссылка имеет вид "sha256:&lt;hex&gt;"; в БД/чекпойнтах — только ссылки, никогда байты.
/// </summary>
public sealed class FsBinaryStore(StorageOptions options)
{
    private readonly string _root = Path.GetFullPath(options.BinaryRoot);
    private readonly object _gate = new();

    public async Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var reference = "sha256:" + hash;
        var blobPath = BlobPath(hash);
        var metaPath = blobPath + ".meta.json";

        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(blobPath)!);
            if (!File.Exists(blobPath))
                File.WriteAllBytes(blobPath, bytes);
            var meta = ReadMeta(metaPath) ?? new BinaryMeta(0, contentType, bytes.Length,
                DateTimeOffset.UtcNow, Expiry());
            meta = meta with
            {
                RefCount = meta.RefCount + 1,
                ContentType = contentType ?? meta.ContentType,
            };
            WriteMeta(metaPath, meta);
        }

        return reference;
    }

    public Task<Stream> GetAsync(string reference, CancellationToken ct)
    {
        var hash = ParseHash(reference);
        var blobPath = BlobPath(hash);
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(blobPath))
            throw new KeyNotFoundException($"BinaryStore: ссылка не найдена: {reference}");
        return Task.FromResult<Stream>(File.OpenRead(blobPath));
    }

    public Task DeleteAsync(string reference, CancellationToken ct)
    {
        // §1.3: удаление ссылки декрементирует refCount; сам блоб убирает GC
        // после истечения TTL при refCount=0 (данные живут до CollectGarbage).
        var hash = ParseHash(reference);
        var metaPath = BlobPath(hash) + ".meta.json";
        lock (_gate)
        {
            var meta = ReadMeta(metaPath);
            if (meta is not null)
                WriteMeta(metaPath, meta with { RefCount = Math.Max(0, meta.RefCount - 1) });
        }
        return Task.CompletedTask;
    }

    /// <summary>GC: удалить блобы с refCount ≤ 0 после истечения TTL (§1.3).</summary>
    public Task<int> CollectGarbageAsync(CancellationToken ct)
    {
        var removed = 0;
        if (!Directory.Exists(_root)) return Task.FromResult(0);
        foreach (var metaPath in Directory.EnumerateFiles(_root, "*.meta.json", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                var meta = ReadMeta(metaPath);
                if (meta is null || meta.RefCount > 0 || meta.ExpiresAt > DateTimeOffset.UtcNow) continue;
                File.Delete(metaPath[..^".meta.json".Length]);   // блоб без суффикса
                File.Delete(metaPath);
                removed++;
            }
        }
        return Task.FromResult(removed);
    }

    private DateTimeOffset Expiry() => DateTimeOffset.UtcNow + options.BinaryTtl;

    private string BlobPath(string hash) => Path.Combine(_root, hash[..2], hash);

    private static string ParseHash(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!reference.StartsWith("sha256:", StringComparison.Ordinal) || reference.Length != 71
            || reference[7..].Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidOperationException($"BinaryStore: некорректная ссылка: {reference}");
        return reference["sha256:".Length..];
    }

    private static BinaryMeta? ReadMeta(string metaPath)
        => File.Exists(metaPath)
            ? JsonSerializer.Deserialize<BinaryMeta>(File.ReadAllText(metaPath))
            : null;

    private static void WriteMeta(string metaPath, BinaryMeta meta)
        => File.WriteAllText(metaPath, JsonSerializer.Serialize(meta));

    // IBinaryStore-адаптер: BlockContext.Binary получает ссылочную семантику порта
    private sealed class StoreAdapter(FsBinaryStore store) : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => store.PutAsync(stream, contentType, ct);

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => store.GetAsync(reference, ct);

        public Task DeleteAsync(string reference, CancellationToken ct)
            => store.DeleteAsync(reference, ct);
    }

    /// <summary>Порт IBinaryStore поверх этого хранилища (для BlockContext.Binary).</summary>
    public IBinaryStore AsPort() => new StoreAdapter(this);
}
