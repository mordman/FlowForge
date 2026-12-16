using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2a — аутентификация/авторизация (§4.16, §13): OAuth2 (fake-HTTP),
/// OIDC discovery, LDAP (fake-порт), JWT roundtrip, ApiKey, TOTP RFC 6238, RBAC.</summary>
public sealed class AuthnBlocksTests
{
    private sealed record CapturedRequest(string Url, string Body, string? Authorization);

    private sealed class FakeHttp : IHttpClientFactory
    {
        public readonly List<CapturedRequest> Requests = [];
        private readonly string _body;

        public FakeHttp(string body) => _body = body;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(FakeHttp owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var requestBody = request.Content is null
                    ? "" : await request.Content.ReadAsStringAsync(ct);
                owner.Requests.Add(new CapturedRequest(
                    request.RequestUri?.ToString() ?? "",
                    requestBody,
                    request.Headers.Authorization?.ToString()));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(owner._body, Encoding.UTF8, "application/json"),
                };
            }
        }
    }

    private sealed class FakeLdap(bool allow) : ILdapProvider
    {
        public Task<LdapAuthResult> AuthenticateAsync(
            string host, int port, string baseDn, string username, string password,
            string? searchFilter, CancellationToken ct)
            => Task.FromResult(allow
                ? new LdapAuthResult(true, $"uid={username},{baseDn}", null)
                : new LdapAuthResult(false, null, "invalid credentials"));
    }

    private sealed class FakePermissions(bool allow) : IPermissionEvaluator
    {
        public Task<PermissionDecision> EvaluateAsync(BlockContext ctx, CancellationToken ct)
            => Task.FromResult(new PermissionDecision(
                allow, allow ? null : "нет прав", allow ? null : "policy-x"));
    }

    private static async Task<InMemoryCredentialHub> HubAsync(
        string id, IReadOnlyDictionary<string, string> fields)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync(id, "httpBasic", fields);
        return hub;
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;
    private static List<Item> Run(BlockResult result, string port = "main")
        => [.. result.EffectivePorts.GetValueOrDefault(port) ?? []];

    private static Item ItemOf(string json) => new((JsonNode.Parse(json) as JsonObject)!);

    [Fact]
    public async Task ValidateCredentials_checks_required_fields()
    {
        var block = new ValidateCredentialsBlock();
        var hub = await HubAsync("oauth", new Dictionary<string, string> { ["clientId"] = "a" });
        var ctx = TestBlocks.Ctx(Config("""
            { "credential": "cred://oauth", "requiredFields": ["clientId", "clientSecret"] }
            """), credentials: hub);
        var result = await block.ExecuteAsync(ctx, CancellationToken.None);

        Assert.Empty(Run(result));
        var invalid = Assert.Single(Run(result, "invalid"));
        Assert.Equal(["clientSecret"],
            invalid.Json["missing"]!.AsArray().Select(m => (string?)m).ToList());

        var ok = await block.ExecuteAsync(TestBlocks.Ctx(Config(
            "{ \"credential\": \"cred://oauth\", \"requiredFields\": [\"clientId\"] }"),
            [ItemOf("{}")], credentials: hub), CancellationToken.None);
        Assert.Single(Run(ok));
        Assert.True((bool)Run(ok)[0].Json["credentialValid"]!);
    }

    [Fact]
    public async Task OAuth2_client_credentials_posts_grant_and_parses_token()
    {
        var http = new FakeHttp("""{"access_token": "AT-1", "token_type": "Bearer", "expires_in": 3600}""");
        var hub = await HubAsync("oauth", new Dictionary<string, string>
        {
            ["tokenUrl"] = "https://id.test/token",
            ["clientId"] = "client-1",
            ["clientSecret"] = "secret-1",
        });
        var block = new OAuth2ClientCredentialsBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://oauth", "scope": "read" }"""),
            credentials: hub, http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.Equal("AT-1", (string)item.Json["accessToken"]!);

        var request = Assert.Single(http.Requests);
        Assert.Equal("https://id.test/token", request.Url);
        Assert.StartsWith("Basic ", request.Authorization);
        Assert.Contains("client-1", Encoding.UTF8.GetString(Convert.FromBase64String(
            request.Authorization!["Basic ".Length..])));
        Assert.Contains("grant_type=client_credentials", request.Body);
        Assert.Contains("scope=read", request.Body);
    }

    [Fact]
    public async Task OAuth2_auth_code_builds_url_and_exchanges_code()
    {
        var hub = await HubAsync("oauth", new Dictionary<string, string>
        {
            ["authUrl"] = "https://id.test/authorize",
            ["tokenUrl"] = "https://id.test/token",
            ["clientId"] = "client-1",
            ["clientSecret"] = "secret-1",
            ["redirectUri"] = "https://app.test/cb",
        });
        var block = new OAuth2AuthCodeBlock();

        var url = await block.ExecuteAsync(TestBlocks.Ctx(Config("""
            { "credential": "cred://oauth", "mode": "authorizeUrl", "state": "xyz" }
            """), credentials: hub, http: new FakeHttp("")), CancellationToken.None);
        var urlItem = Assert.Single(Run(url));
        var authorizeUrl = (string)urlItem.Json["authorizeUrl"]!;
        Assert.Contains("response_type=code", authorizeUrl);
        Assert.Contains("client_id=client-1", authorizeUrl);
        Assert.Contains("state=xyz", authorizeUrl);

        var http = new FakeHttp("""{"access_token": "AT-2", "refresh_token": "RT-9"}""");
        var exchange = await block.ExecuteAsync(TestBlocks.Ctx(Config("""
            { "credential": "cred://oauth", "mode": "exchange", "code": "={{ 'auth-code-7' }}" }
            """), credentials: hub, http: http), CancellationToken.None);
        var token = Assert.Single(Run(exchange));
        Assert.Equal("AT-2", (string)token.Json["accessToken"]!);
        var form = Assert.Single(http.Requests).Body;
        Assert.Contains("grant_type=authorization_code", form);
        Assert.Contains("code=auth-code-7", form);
    }

    [Fact]
    public async Task OidcSso_reads_discovery_and_compares_issuer()
    {
        var http = new FakeHttp("""
            { "issuer": "https://id.test", "authorization_endpoint": "https://id.test/authorize",
              "token_endpoint": "https://id.test/token", "jwks_uri": "https://id.test/jwks" }
            """);
        var block = new OidcSsoBlock();
        var result = await block.ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "issuer": "https://id.test/" }"""), http: http), CancellationToken.None);

        var item = Assert.Single(Run(result));
        Assert.True((bool)item.Json["issuerMatches"]!);
        Assert.Equal("https://id.test/token", (string)item.Json["tokenEndpoint"]!);
        Assert.Equal("https://id.test/jwks", (string)item.Json["jwksUri"]!);
    }

    [Fact]
    public async Task LdapAd_splits_authenticated_and_failed_by_ports()
    {
        var block = new LdapAdBlock(new FakeLdap(allow: true));
        var items = new List<Item> { ItemOf("""{"user": "ada", "password": "p"}""") };
        var config = Config("""{ "host": "ldap.test", "baseDn": "dc=test" }""");

        var ok = await block.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);
        var okItem = Assert.Single(Run(ok));
        Assert.True((bool)okItem.Json["ldapAuthenticated"]!);
        Assert.Equal("uid=ada,dc=test", (string)okItem.Json["ldapDn"]!);
        Assert.Empty(Run(ok, "error"));

        var failedBlock = new LdapAdBlock(new FakeLdap(allow: false));
        var failed = await failedBlock.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);
        Assert.Empty(Run(failed));
        var failure = Assert.Single(Run(failed, "error"));
        Assert.False((bool)failure.Json["ldapAuthenticated"]!);
    }

    [Fact]
    public async Task Jwt_issue_and_validate_roundtrip()
    {
        var hub = await HubAsync("jwt", new Dictionary<string, string>
        {
            ["secret"] = "0123456789abcdef0123456789abcdef0123",
            ["issuer"] = "ff-test",
            ["audience"] = "api",
        });
        var issued = await new JwtIssueBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "credential": "cred://jwt", "subject": "={{ 'user-1' }}",
              "claims": { "role": "={{ 'admin' }}" }, "expiryMinutes": 10 }
            """), [ItemOf("""{"n": 1}""")], credentials: hub), CancellationToken.None);
        var token = (string)Run(issued)[0].Json["token"]!;
        Assert.NotEmpty(token);

        var validated = await new JwtValidateBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://jwt" }"""),
            [ItemOf($$"""{"token": "{{token.Replace("\n", "")}}"}""")], credentials: hub), CancellationToken.None);
        var okItem = Assert.Single(Run(validated));
        Assert.True((bool)okItem.Json["jwtValid"]!);

        // чужой секрет → невалиден
        var otherHub = await HubAsync("jwt2", new Dictionary<string, string> { ["secret"] = "another-secret!!" });
        var rejected = await new JwtValidateBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://jwt2" }"""),
            [ItemOf("""{"token": "bad"}""")], credentials: otherHub), CancellationToken.None);
        Assert.Empty(Run(rejected));
        Assert.Single(Run(rejected, "error"));
    }

    [Fact]
    public async Task Jwt_expired_token_is_rejected()
    {
        var hub = await HubAsync("jwt", new Dictionary<string, string> { ["secret"] = "expired-secret-key-0123456789abcdef" });
        // токен с просроченным Expires — собираем напрямую (блок зажимает expiryMinutes >= 1)
        var descriptor = new Microsoft.IdentityModel.Tokens.SecurityTokenDescriptor
        {
            Expires = DateTime.UtcNow.AddMinutes(-10),
            SigningCredentials = new Microsoft.IdentityModel.Tokens.SigningCredentials(
                new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
                    System.Text.Encoding.UTF8.GetBytes("expired-secret-key-0123456789abcdef")),
                Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256),
        };
        var token = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().CreateToken(descriptor);

        var validated = await new JwtValidateBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "credential": "cred://jwt" }"""),
            [ItemOf($"{{\"token\": \"{token}\"}}")], credentials: hub), CancellationToken.None);
        Assert.Empty(Run(validated));
        Assert.Single(Run(validated, "error"));
    }

    [Fact]
    public async Task ApiKey_generate_and_verify_roundtrip()
    {
        List<Item> items = [ItemOf("{}")];
        var generated = await new ApiKeyBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "mode": "generate", "prefix": "ff" }"""), items), CancellationToken.None);
        var key = (string)Run(generated)[0].Json["apiKey"]!;
        var hash = (string)Run(generated)[0].Json["apiKeyHash"]!;
        Assert.StartsWith("ff_", key);
        Assert.Equal(64, hash.Length);

        var matched = await new ApiKeyBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "mode": "verify" }"""),
            [ItemOf($$"""{"apiKey": "{{key}}", "apiKeyHash": "{{hash}}"}""")]), CancellationToken.None);
        Assert.True((bool)Assert.Single(Run(matched)).Json["apiKeyValid"]!);

        var wrong = await new ApiKeyBlock().ExecuteAsync(TestBlocks.Ctx(Config(
            """{ "mode": "verify" }"""),
            [ItemOf("""{"apiKey": "ff_wrong", "apiKeyHash": "00"}""")]), CancellationToken.None);
        Assert.Empty(Run(wrong));
        Assert.Single(Run(wrong, "error"));
    }

    [Fact]
    public async Task TotpMfa_matches_rfc6238_vector_and_verifies_with_drift()
    {
        // RFC 6238, SHA1, 8 цифр, секрет "12345678901234567890" (base32 GEZD…), T=59 → 94287082
        var config = Config("""
            { "secretBase32": "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ",
              "digits": 8, "timestamp": "1970-01-01T00:00:59Z" }
            """);
        var generated = await new TotpMfaBlock().ExecuteAsync(
            TestBlocks.Ctx(config, [ItemOf("{}")]), CancellationToken.None);
        Assert.Equal("94287082", (string)Run(generated)[0].Json["code"]!);

        var verifyConfig = Config("""
            { "secretBase32": "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ",
              "mode": "verify", "digits": 8, "timestamp": "1970-01-01T00:01:05Z", "driftSteps": 1 }
            """);
        var verified = await new TotpMfaBlock().ExecuteAsync(TestBlocks.Ctx(verifyConfig,
            [ItemOf("""{"code": "94287082"}""")]), CancellationToken.None);
        Assert.True((bool)Assert.Single(Run(verified)).Json["totpValid"]!);   // окно ±1 шаг

        var rejected = await new TotpMfaBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "secretBase32": "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ",
              "mode": "verify", "digits": 8, "timestamp": "1970-01-01T00:00:59Z" }
            """), [ItemOf("""{"code": "00000000"}""")]), CancellationToken.None);
        Assert.Single(Run(rejected, "error"));
    }

    [Fact]
    public async Task Check_permission_role_and_policy_use_evaluator_ports()
    {
        List<Item> items = [ItemOf("""{"n": 1}""")];

        var allowed = await new CheckPermissionBlock(new FakePermissions(true)).ExecuteAsync(
            TestBlocks.Ctx(Config("""{ "resource": "workflow:wf-1", "action": "run" }"""), items),
            CancellationToken.None);
        Assert.True((bool)Assert.Single(Run(allowed)).Json["allowed"]!);
        Assert.Equal("workflow:wf-1:run", (string)Run(allowed)[0].Json["permission"]!);
        Assert.Empty(Run(allowed, "denied"));

        var denied = await new CheckRoleBlock(new FakePermissions(false)).ExecuteAsync(
            TestBlocks.Ctx(Config("""{ "role": "admin" }"""), items), CancellationToken.None);
        Assert.Empty(Run(denied));
        var denial = Assert.Single(Run(denied, "denied"));
        Assert.False((bool)denial.Json["allowed"]!);
        Assert.Equal("policy-x", (string)denial.Json["deniedBy"]!);
        Assert.Equal("admin", (string)denial.Json["role"]!);

        var policyDenied = await new CheckPolicyBlock(new FakePermissions(false)).ExecuteAsync(
            TestBlocks.Ctx(Config("""{ "policy": "etl-daily" }"""), items), CancellationToken.None);
        Assert.Single(Run(policyDenied, "denied"));
    }
}
