using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Разрешения пакета (§5.4): deny-by-default — всё выключено,
/// включается явно в манифесте. Enforce — PermissionGuardedBlock.</summary>
public sealed record PackagePermissions(
    bool Network = false, string Filesystem = "none", bool Db = false);

/// <summary>Манифест внешнего пакета блоков (§5.4): packageId, version, publisher,
/// blocks (TypeIds), entryAssembly, minPlatform, dependencies, permissions,
/// signature (HMAC-SHA256 PackageId|Version|Checksum), checksum (sha256 DLL).</summary>
public sealed record BlockPackageManifest(
    string PackageId,
    string Version,
    string Publisher,
    IReadOnlyList<string> Blocks,
    string EntryAssembly,
    string MinPlatform,
    IReadOnlyList<string> Dependencies,
    PackagePermissions Permissions,
    string Signature,
    string Checksum);

/// <summary>Запись маркета блоков: статус проверки пакета.</summary>
public sealed record MarketplaceEntry(
    string PackageId, string Version, string Publisher,
    string Category, string Status, string Checksum,
    DateTimeOffset? VerifiedAt = null, string? Error = null);

/// <summary>Внутренний реестр «Маркет блоков» (§5.4): категории и статусы
/// проверки пакетов. Сохранение/загрузка — артефакт block-marketplace.json.</summary>
public sealed class BlockMarketplace
{
    private readonly ConcurrentDictionary<string, MarketplaceEntry> _entries = new(StringComparer.Ordinal);

    public string Key(string packageId, string version) => $"{packageId}@{version}";

    public void Record(MarketplaceEntry entry)
        => _entries[Key(entry.PackageId, entry.Version)] = entry;

    public MarketplaceEntry? Get(string packageId, string version)
        => _entries.TryGetValue(Key(packageId, version), out var entry) ? entry : null;

    public IReadOnlyList<MarketplaceEntry> List()
        => [.. _entries.Values.OrderBy(e => e.PackageId, StringComparer.Ordinal)];

    public JsonObject ToJson() => new()
    {
        ["generatedAt"] = DateTimeOffset.UtcNow,
        ["entries"] = new JsonArray(
            [.. List().Select(e => (JsonNode?)new JsonObject
            {
                ["packageId"] = e.PackageId,
                ["version"] = e.Version,
                ["publisher"] = e.Publisher,
                ["category"] = e.Category,
                ["status"] = e.Status,
                ["checksum"] = e.Checksum,
                ["verifiedAt"] = e.VerifiedAt,
                ["error"] = e.Error,
            })]),
    };
}

/// <summary>Обёртка пакетного блока: enforce permissions (§5.4 deny-by-default)
/// — запрещённые порты контекста подменяются на throwing-заглушки ДО исполнения.</summary>
public sealed class PermissionGuardedBlock(IBlock inner, PackagePermissions permissions) : IBlock
{
    public string TypeId => inner.TypeId;
    public string Version => inner.Version;
    public BlockSchema Schema => inner.Schema;

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var guarded = ctx;
        if (!permissions.Network)
            guarded = guarded with { Http = DenyHttpClientFactory.Instance };
        if (!permissions.Db)
            guarded = guarded with { Db = DenyDbProviderFactory.Instance };
        if (permissions.Filesystem == "none")
            guarded = guarded with { Binary = DenyBinaryStore.Instance };
        return inner.ExecuteAsync(guarded, ct);
    }
}

internal sealed class DenyHttpClientFactory : IHttpClientFactory
{
    public static readonly DenyHttpClientFactory Instance = new();

    public HttpClient CreateClient(string name)
        => throw new InvalidOperationException(
            $"блок '{name}' из пакета: network запрещён (permissions.network=false, §5.4)");
}

internal sealed class DenyDbProviderFactory : IDbProviderFactory
{
    public static readonly DenyDbProviderFactory Instance = new();

    public System.Data.Common.DbConnection Create(string provider, string connectionString)
        => throw new InvalidOperationException("блок из пакета: db запрещён (permissions.db=false, §5.4)");
}

internal sealed class DenyBinaryStore : IBinaryStore
{
    public static readonly DenyBinaryStore Instance = new();

    public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
        => throw new InvalidOperationException("блок из пакета: filesystem=none (§5.4)");

    public Task<Stream> GetAsync(string reference, CancellationToken ct)
        => throw new InvalidOperationException("блок из пакета: filesystem=none (§5.4)");

    public Task DeleteAsync(string reference, CancellationToken ct)
        => throw new InvalidOperationException("блок из пакета: filesystem=none (§5.4)");
}

/// <summary>Загрузчик внешних пакетов (§5.4): checksum sha256 → HMAC-подпись →
/// изолированный collectible AssemblyLoadContext → регистрация в BlockRegistry
/// (обёртка PermissionGuardedBlock) → запись в маркет. Подпись — HMAC-SHA256 по
/// ключу платформы (PKI-инфраструктура ключей — M5; механика подписи честная).
/// IPC-изоляция в отдельном процессе — M5.</summary>
public sealed class BlockPackageLoader(
    BlockRegistry registry, BlockMarketplace marketplace, string signingKey)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<MarketplaceEntry> LoadAsync(
        string packageDirectory, CancellationToken ct = default)
    {
        var manifestPath = Path.Combine(packageDirectory, "package.json");
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"манифест не найден: {manifestPath}");
        var manifest = JsonSerializer.Deserialize<BlockPackageManifest>(
            await File.ReadAllTextAsync(manifestPath, ct), Json)
            ?? throw new InvalidOperationException("пустой манифест package.json");

        var assemblyPath = Path.Combine(packageDirectory, manifest.EntryAssembly);
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException($"entryAssembly не найден: {assemblyPath}");
        var assemblyBytes = await File.ReadAllBytesAsync(assemblyPath, ct);

        // 1) checksum: sha256 DLL
        var checksum = Convert.ToHexString(
            SHA256.HashData(assemblyBytes)).ToLowerInvariant();
        if (checksum != manifest.Checksum.ToLowerInvariant())
            return Reject(manifest, $"checksum не совпал: манифест {manifest.Checksum}, факт {checksum}");

        // 2) подпись: HMAC-SHA256(PackageId|Version|Checksum)
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
        var signature = Convert.ToHexString(hmac.ComputeHash(
            Encoding.UTF8.GetBytes($"{manifest.PackageId}|{manifest.Version}|{checksum}")))
            .ToLowerInvariant();
        if (signature != manifest.Signature.ToLowerInvariant())
            return Reject(manifest, "подпись пакета не прошла проверку (HMAC-SHA256)");

        // 3) изолированная загрузка: collectible ALC, зависимости — из Default
        var context = new AssemblyLoadContext($"pkg-{manifest.PackageId}", isCollectible: true);
        context.Resolving += (loadContext, name) =>
            AssemblyLoadContext.Default.Assemblies.FirstOrDefault(
                a => a.GetName().Name == name.Name);
        using var stream = new MemoryStream(assemblyBytes);
        var assembly = context.LoadFromStream(stream);

        // 4) активация заявленных блоков + enforce permissions
        var registered = new List<string>();
        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(IBlock).IsAssignableFrom(type)) continue;
            if (Activator.CreateInstance(type) is not IBlock block) continue;
            if (!manifest.Blocks.Contains(block.TypeId, StringComparer.Ordinal)) continue;
            if (registry.Exists(block.TypeId))
                throw new InvalidOperationException(
                    $"блок '{block.TypeId}' пакета {manifest.PackageId} конфликтует с реестром");
            registry.Add(new PermissionGuardedBlock(block, manifest.Permissions));
            registered.Add(block.TypeId);
        }
        if (registered.Count == 0)
            return Reject(manifest, "в entryAssembly не найдено блоков из manifest.blocks");

        var entry = new MarketplaceEntry(
            manifest.PackageId, manifest.Version, manifest.Publisher,
            Category: "external", Status: "verified", Checksum: checksum,
            VerifiedAt: DateTimeOffset.UtcNow);
        marketplace.Record(entry);
        return entry;
    }

    private MarketplaceEntry Reject(BlockPackageManifest manifest, string error)
    {
        var entry = new MarketplaceEntry(
            manifest.PackageId, manifest.Version, manifest.Publisher,
            Category: "external", Status: "rejected",
            Checksum: manifest.Checksum, Error: error);
        marketplace.Record(entry);
        throw new InvalidOperationException(
            $"пакет {manifest.PackageId}@{manifest.Version} отклонён: {error}");
    }
}
