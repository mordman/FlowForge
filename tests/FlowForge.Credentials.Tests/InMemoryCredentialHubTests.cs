using System.Text.Json;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Credentials.Tests;

/// <summary>CredentialHub M1.2 (§7): write-only, AES-GCM at rest, JIT-резолв, секрет-канарейка (§16).</summary>
public sealed class InMemoryCredentialHubTests
{
    private static readonly string Canary = "CANARY-9f3a-secret";

    [Fact]
    public async Task Upsert_list_resolve_roundtrip()
    {
        var hub = new InMemoryCredentialHub("t1");
        await hub.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string>
        {
            ["host"] = "smtp.example.test",
            ["password"] = Canary,
        });
        await hub.UpsertAsync("telegram", "apiKey", new Dictionary<string, string> { ["botToken"] = "123:abc" });

        var listed = await hub.ListAsync();
        Assert.Equal(2, listed.Count);
        Assert.Equal("smtp", listed[0].Id);
        Assert.Equal("httpBasic", listed[0].Kind);

        var resolved = await hub.ResolveAsync("cred://smtp", CancellationToken.None);
        Assert.Equal("httpBasic", resolved.Kind);
        Assert.Equal("smtp.example.test", resolved["host"]);
        Assert.Equal(Canary, resolved["password"]);
    }

    [Fact]
    public async Task List_never_exposes_values_write_only_canary()
    {
        var hub = new InMemoryCredentialHub("t1");
        await hub.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string> { ["password"] = Canary });

        var dump = JsonSerializer.Serialize(await hub.ListAsync());
        Assert.DoesNotContain(Canary, dump);
    }

    [Fact]
    public async Task Unknown_reference_throws()
        => await Assert.ThrowsAsync<KeyNotFoundException>(
            () => new InMemoryCredentialHub("t1").ResolveAsync("cred://nope", CancellationToken.None));

    [Fact]
    public async Task Delete_then_resolve_throws()
    {
        var hub = new InMemoryCredentialHub("t1");
        await hub.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string> { ["password"] = Canary });
        await hub.DeleteAsync("smtp");

        await Assert.ThrowsAsync<KeyNotFoundException>(() => hub.ResolveAsync("cred://smtp", CancellationToken.None));
    }

    [Fact]
    public async Task Invalid_ref_format_throws()
        => await Assert.ThrowsAsync<InvalidOperationException>(
            () => new InMemoryCredentialHub("t1").ResolveAsync("smtp-no-scheme", CancellationToken.None));

    [Fact]
    public async Task Tenants_are_isolated()
    {
        var hubA = new InMemoryCredentialHub("tenant-a");
        var hubB = new InMemoryCredentialHub("tenant-b");
        await hubA.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string> { ["password"] = "A" });
        await hubB.UpsertAsync("smtp", "httpBasic", new Dictionary<string, string> { ["password"] = "B" });

        Assert.Equal("A", (await hubA.ResolveAsync("cred://smtp", CancellationToken.None))["password"]);
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => new InMemoryCredentialHub("tenant-c").ResolveAsync("cred://smtp", CancellationToken.None));
    }

    [Fact]
    public async Task Fields_survive_unicode_roundtrip()
    {
        var hub = new InMemoryCredentialHub("t1", new CredentialHubOptions
        {
            MasterKeyBase64 = Convert.ToBase64String(new byte[32]),
        });
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "пароль-密码",
        });

        Assert.Equal("пароль-密码", (await hub.ResolveAsync("cred://db", CancellationToken.None))["connectionString"]);
    }
}
