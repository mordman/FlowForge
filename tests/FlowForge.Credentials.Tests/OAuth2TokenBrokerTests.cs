using System.Net;
using System.Text;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Credentials.Tests;

/// <summary>M2.3 — OAuth2-брокер (§7): кэш, раннее обновление, ротация refresh,
/// интеграция с хабом (обогащение accessToken + write-back), обратная совместимость.</summary>
public sealed class OAuth2TokenBrokerTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(string? Body, string? Auth)> Requests { get; } = [];

        public Func<string, (int Status, string Json)> Respond { get; set; }
            = _ => (200, """{ "access_token": "t-static", "expires_in": 3600 }""");

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((body, request.Headers.Authorization?.ToString()));
            var (status, json) = Respond(body ?? "");
            return new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    private static IReadOnlyDictionary<string, string> Cred(
        string? refreshToken = null, string scope = "read")
    {
        var fields = new Dictionary<string, string>
        {
            ["tokenUrl"] = "https://idp.test/oauth/token",
            ["clientId"] = "client-1",
            ["clientSecret"] = "secret-1",
            ["scope"] = scope,
        };
        if (refreshToken is not null)
            fields["refreshToken"] = refreshToken;
        return fields;
    }

    [Fact]
    public async Task Client_credentials_is_cached_per_credential()
    {
        var handler = new FakeHandler();
        var broker = new OAuth2TokenBroker(() => new HttpClient(handler));

        var first = await broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None);
        var second = await broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None);

        Assert.Equal("t-static", first.AccessToken);
        Assert.Same(first, second);                    // из кэша — без второго запроса
        Assert.Single(handler.Requests);               // 1 вызов token endpoint
        Assert.Contains("grant_type=client_credentials", handler.Requests[0].Body);
        Assert.Contains("scope=read", handler.Requests[0].Body);
        Assert.StartsWith("Basic ", handler.Requests[0].Auth);   // Basic: clientId:clientSecret
    }

    [Fact]
    public async Task Different_credentials_fetch_independently()
    {
        var handler = new FakeHandler();
        var broker = new OAuth2TokenBroker(() => new HttpClient(handler));

        await broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None);
        await broker.ResolveTokenAsync("cred://b", Cred(), CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);       // кэш — по ссылке креда
    }

    [Fact]
    public async Task Expired_lease_refetches_token()
    {
        var handler = new FakeHandler();
        var call = 0;
        handler.Respond = _ =>
        {
            call++;
            return (200, $$"""{ "access_token": "t-{{call}}", "expires_in": 3 }""");
        };
        var broker = new OAuth2TokenBroker(() => new HttpClient(handler));

        var first = await broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None);
        Assert.Equal("t-1", first.AccessToken);
        Assert.True(first.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(3));   // раннее обновление съело запас

        await Task.Delay(2600);                        // lease (3с − 1с margin) истёк
        var second = await broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None);

        Assert.Equal("t-2", second.AccessToken);      // повторный fetch
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Refresh_token_grant_rotates_and_uses_new_token_next_time()
    {
        var handler = new FakeHandler();
        var round = 0;
        handler.Respond = body =>
        {
            round++;
            var token = body.Contains("refresh_token=r1") ? "n1" : "n2";
            return (200, $$"""{ "access_token": "a-{{round}}", "expires_in": 3600, "refresh_token": "{{token}}" }""");
        };
        var broker = new OAuth2TokenBroker(() => new HttpClient(handler));

        var first = await broker.ResolveTokenAsync("cred://a", Cred(refreshToken: "r1"), CancellationToken.None);
        Assert.Contains("grant_type=refresh_token", handler.Requests[0].Body);
        Assert.Contains("refresh_token=r1", handler.Requests[0].Body);
        Assert.Equal("n1", first.RefreshToken);       // ротация

        // смоделировать экспирацию: тот же брокер, другой ref-ключ = принудительный fetch
        var second = await broker.ResolveTokenAsync("cred://a2", Cred(refreshToken: "n1"), CancellationToken.None);
        Assert.Contains("refresh_token=n1", handler.Requests[1].Body);   // следующий grant — ротированным токеном
        Assert.Equal("n2", second.RefreshToken);
    }

    [Fact]
    public async Task Hub_enriches_oauth2_credential_and_writes_back_rotation()
    {
        var handler = new FakeHandler();
        handler.Respond = body => body.Contains("refresh_token=r-old")
            ? (200, """{ "access_token": "a-fresh", "expires_in": 3600, "refresh_token": "r-new" }""")
            : (200, """{ "access_token": "a-fresh", "expires_in": 3600, "refresh_token": "r-new" }""");
        var hub = new InMemoryCredentialHub("t-test", tokenBroker: new OAuth2TokenBroker(() => new HttpClient(handler)));
        await hub.UpsertAsync("idp", "oauth2", new Dictionary<string, string>
        {
            ["tokenUrl"] = "https://idp.test/oauth/token",
            ["clientId"] = "client-1",
            ["clientSecret"] = "secret-1",
            ["refreshToken"] = "r-old",
        });

        var resolved = await hub.ResolveAsync("cred://idp", CancellationToken.None);

        Assert.Equal("a-fresh", resolved["accessToken"]);   // обогащение
        Assert.Equal("r-new", resolved["refreshToken"]);    // ротированный токен в резолве
        Assert.Single(handler.Requests);
        Assert.Contains("refresh_token=r-old", handler.Requests[0].Body);

        // write-back: после экспирации хаб шлёт уже НОВЫЙ refresh-токен
        var hub2 = new InMemoryCredentialHub("t-test2", tokenBroker: new OAuth2TokenBroker(() => new HttpClient(handler)));
        await hub2.UpsertAsync("idp", "oauth2", new Dictionary<string, string>
        {
            ["tokenUrl"] = "https://idp.test/oauth/token",
            ["clientId"] = "client-1",
            ["refreshToken"] = "r-new",
        });
        await hub2.ResolveAsync("cred://idp", CancellationToken.None);
        Assert.Contains("refresh_token=r-new", handler.Requests[1].Body);
    }

    [Fact]
    public async Task Hub_without_broker_resolves_statically_as_before()
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("plain", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "Data Source=x.db",
        });

        var resolved = await hub.ResolveAsync("cred://plain", CancellationToken.None);

        Assert.Equal("Data Source=x.db", resolved["connectionString"]);   // без брокера ничего не меняется
    }

    [Fact]
    public async Task Token_endpoint_error_is_descriptive()
    {
        var handler = new FakeHandler
        {
            Respond = _ => (400, """{ "error": "invalid_client" }"""),
        };
        var broker = new OAuth2TokenBroker(() => new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => broker.ResolveTokenAsync("cred://a", Cred(), CancellationToken.None));

        Assert.Contains("400", ex.Message);
        Assert.Contains("invalid_client", ex.Message);
    }
}
