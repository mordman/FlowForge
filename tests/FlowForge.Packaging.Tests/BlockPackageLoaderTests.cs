using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using Xunit;

namespace FlowForge.Packaging.Tests;

/// <summary>Пакетные блоки-фикстуры: эта же сборка выступает «внешним пакетом».</summary>
[Block("PKG.Echo", "1.0.0", Category = "PKG", DisplayName = "Echo (пакет)")]
public sealed class PackageEchoBlock : IBlock
{
    public string TypeId => "PKG.Echo";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version,
        JsonNode.Parse("""{ "type": "object", "properties": { } }""")!.AsObject());

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["echo"] = "пакет" })],
        }));
}

[Block("PKG.HttpCaller", "1.0.0", Category = "PKG", DisplayName = "HttpCaller (пакет)")]
public sealed class PackageHttpCallerBlock : IBlock
{
    public string TypeId => "PKG.HttpCaller";
    public string Version => "1.0.0";
    public BlockSchema Schema => new(TypeId, Version,
        JsonNode.Parse("""{ "type": "object", "properties": { } }""")!.AsObject());

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        using var client = ctx.Http.CreateClient("pkg");   // право network
        await Task.Yield();
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["called"] = true })],
        });
    }
}

/// <summary>M4.4 — внешние пакеты (§5.4): подпись/checksum, ALC-изоляция,
/// permissions deny-by-default, маркет.</summary>
public sealed class BlockPackageLoaderTests
{
    private const string SigningKey = "test-signing-key";

    private sealed class StubCredentials : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => throw new InvalidOperationException("креды в тесте недоступны");
    }

    private sealed class StubBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream stream, string? contentType, CancellationToken ct)
            => throw new InvalidOperationException("binary в тесте недоступен");

        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new InvalidOperationException("binary в тесте недоступен");

        public Task DeleteAsync(string reference, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class StubDb : IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string provider, string connectionString)
            => throw new InvalidOperationException("db в тесте недоступен");
    }

    private sealed class StubHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new HttpClient();
    }

    private static BlockContext Ctx()
        => new("run-1", "b-1", "t", new Batch([]), new JsonObject(), new VariableScope(),
            new StubCredentials(), new StubBinaryStore(), new StubDb(), new StubHttp(),
            CancellationToken.None, BlockType: "PKG");

    private static async Task<string> BuildPackageAsync(
        string packageId, string version, PackagePermissions permissions,
        string[] blockIds, bool corruptChecksum = false, string? badSignature = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ff-pkg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var source = Assembly.GetExecutingAssembly().Location;
        var entryAssembly = Path.GetFileName(source);
        File.Copy(source, Path.Combine(dir, entryAssembly), overwrite: true);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(dir, entryAssembly));
        var checksum = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (corruptChecksum == true)
            checksum = (checksum[0] == '0' ? '1' : '0') + checksum[1..];   // гарантированно другой первый символ
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(SigningKey));
        var signature = Convert.ToHexString(hmac.ComputeHash(
            Encoding.UTF8.GetBytes($"{packageId}|{version}|{checksum}"))).ToLowerInvariant();
        if (badSignature is not null)
            signature = badSignature;

        var manifest = new JsonObject
        {
            ["packageId"] = packageId,
            ["version"] = version,
            ["publisher"] = "Acme",
            ["blocks"] = new JsonArray([.. blockIds.Select(b => (JsonNode?)b)]),
            ["entryAssembly"] = entryAssembly,
            ["minPlatform"] = "0.10",
            ["dependencies"] = new JsonArray(),
            ["permissions"] = new JsonObject
            {
                ["network"] = permissions.Network,
                ["filesystem"] = permissions.Filesystem,
                ["db"] = permissions.Db,
            },
            ["signature"] = signature,
            ["checksum"] = checksum,
        };
        await File.WriteAllTextAsync(Path.Combine(dir, "package.json"),
            manifest.ToJsonString());
        return dir;
    }

    private static BlockPackageLoader NewLoader(BlockRegistry registry, BlockMarketplace market)
        => new(registry, market, SigningKey);

    [Fact]
    public async Task Package_with_valid_signature_loads_and_registers_blocks()
    {
        var registry = new BlockRegistry([]);
        var market = new BlockMarketplace();
        var loader = NewLoader(registry, market);
        var dir = await BuildPackageAsync(
            "acme.test", "1.0.0", new PackagePermissions(Network: true),
            ["PKG.Echo", "PKG.HttpCaller"]);

        var entry = await loader.LoadAsync(dir);

        Assert.Equal("verified", entry.Status);
        Assert.True(registry.Exists("PKG.Echo"));
        Assert.True(registry.Exists("PKG.HttpCaller"));
        Assert.Equal("verified", market.Get("acme.test", "1.0.0")!.Status);

        // исполнение загруженного блока: network разрешён — порт сохранён
        var result = await registry.Resolve("PKG.Echo").ExecuteAsync(Ctx(), CancellationToken.None);
        Assert.Equal("пакет", (string?)result.Ports["main"].Single().Json["echo"]!);
    }

    [Fact]
    public async Task Tampered_checksum_and_bad_signature_are_rejected()
    {
        var registry = new BlockRegistry([]);
        var market = new BlockMarketplace();

        var tampered = await BuildPackageAsync(
            "acme.bad-checksum", "1.0.0", new PackagePermissions(),
            ["PKG.Echo"], corruptChecksum: true);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewLoader(registry, market).LoadAsync(tampered));

        var unsigned = await BuildPackageAsync(
            "acme.bad-signature", "1.0.0", new PackagePermissions(),
            ["PKG.Echo"], badSignature: "deadbeef");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewLoader(registry, market).LoadAsync(unsigned));

        Assert.False(registry.Exists("PKG.Echo"));
        Assert.Equal("rejected", market.Get("acme.bad-checksum", "1.0.0")!.Status);
        Assert.Contains("checksum", market.Get("acme.bad-checksum", "1.0.0")!.Error);
        Assert.Equal("rejected", market.Get("acme.bad-signature", "1.0.0")!.Status);
        Assert.Contains("подпись", market.Get("acme.bad-signature", "1.0.0")!.Error);
    }

    [Fact]
    public async Task Permissions_are_denied_by_default()
    {
        var registry = new BlockRegistry([]);
        var market = new BlockMarketplace();
        var dir = await BuildPackageAsync(
            "acme.denied", "1.0.0", new PackagePermissions(),   // всё выключено
            ["PKG.HttpCaller"]);
        await NewLoader(registry, market).LoadAsync(dir);

        // network=false → обёртка подменила Http на throwing-заглушку ДО исполнения
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => registry.Resolve("PKG.HttpCaller").ExecuteAsync(Ctx(), CancellationToken.None));
    }

    [Fact]
    public async Task Marketplace_json_roundtrip_and_duplicate_rejected()
    {
        var registry = new BlockRegistry([]);
        var market = new BlockMarketplace();
        var dir = await BuildPackageAsync(
            "acme.roundtrip", "2.1.0", new PackagePermissions(Network: true), ["PKG.Echo"]);
        await NewLoader(registry, market).LoadAsync(dir);

        var json = market.ToJson();
        var entries = json["entries"]!.AsArray();
        var entry = Assert.Single(entries).AsObject();
        Assert.Equal("acme.roundtrip", (string?)entry["packageId"]!);
        Assert.Equal("verified", (string?)entry["status"]!);

        // артефакт маркета (генерация FF_GEN_MARKET=1; CI-валидация структуры)
        if (Environment.GetEnvironmentVariable("FF_GEN_MARKET") == "1")
        {
            var artifact = Directory.GetCurrentDirectory()
                .Split("tests" + Path.DirectorySeparatorChar)[0];
            Directory.CreateDirectory(Path.Combine(artifact, "registry"));
            await File.WriteAllTextAsync(
                Path.Combine(artifact, "registry/block-marketplace.json"),
                json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        // повторная загрузка того же пакета — конфликт TypeId в реестре
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewLoader(registry, new BlockMarketplace()).LoadAsync(dir));
    }
}
