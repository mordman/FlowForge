using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>AUN-01 ValidateCredentials: проверка наличия креда и обязательных полей (§7, §4.16).</summary>
[Block("AUN.ValidateCredentials", "1.0.0", Category = "AUN", DisplayName = "ValidateCredentials (проверка креда)")]
public sealed class ValidateCredentialsBlock : IBlock
{
    public string TypeId => "AUN.ValidateCredentials";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// ссылка" },
            "requiredFields": { "type": "array", "items": { "type": "string" } }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("AUN.ValidateCredentials: config.credential обязателен");
        var required = (ctx.Config["requiredFields"] as JsonArray)?
            .Select(f => f?.ToString() ?? "").Where(f => f.Length > 0).ToList() ?? [];

        List<string> missing;
        try
        {
            var resolved = await ctx.Credentials.ResolveAsync(credentialRef, ct);
            missing = [.. required.Where(field => resolved[field] is null)];
        }
        catch (KeyNotFoundException)
        {
            missing = ["credential"];
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j => j["credentialValid"] = missing.Count == 0))],
            ["invalid"] = missing.Count == 0 ? [] :
            [new Item(new JsonObject { ["credentialRef"] = credentialRef, ["missing"] = new JsonArray([.. missing.Select(m => JsonValue.Create(m))]) })],
        });
    }
}

/// <summary>AUN-02 OAuth2ClientCredentials: client_credentials grant → access_token (§4.16).</summary>
[Block("AUN.OAuth2ClientCredentials", "1.0.0", Category = "AUN", DisplayName = "OAuth2 client_credentials")]
public sealed class OAuth2ClientCredentialsBlock : IBlock
{
    public string TypeId => "AUN.OAuth2ClientCredentials";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (tokenUrl, clientId, clientSecret)" },
            "scope": { "type": "string" },
            "timeoutMs": { "type": "integer", "default": 10000 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("AUN.OAuth2ClientCredentials: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var tokenUrl = credential["tokenUrl"]
            ?? throw new InvalidOperationException("AUN.OAuth2ClientCredentials: в креде нет tokenUrl");

        using var client = ctx.Http.CreateClient("blocks");
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["scope"] = ctx.Config.Get<string>("scope") ?? "",
            }),
        };
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            Uri.EscapeDataString(credential["clientId"] ?? "")
            + ":" + Uri.EscapeDataString(credential["clientSecret"] ?? "")));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

        using var response = await client.SendAsync(request, ct);
        var payload = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"AUN.OAuth2ClientCredentials: token endpoint HTTP {(int)response.StatusCode}");

        var token = JsonNode.Parse(payload)?["access_token"]?.ToString()
            ?? throw new InvalidOperationException("AUN.OAuth2ClientCredentials: в ответе нет access_token");

        var outJson = new JsonObject { ["accessToken"] = token };
        if (JsonNode.Parse(payload)?["expires_in"] is { } expiresIn)
            outJson["expiresIn"] = (int)expiresIn;
        if (JsonNode.Parse(payload)?["token_type"] is { } tokenType)
            outJson["tokenType"] = tokenType.ToString();
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = [new Item(outJson)] });
    }
}

/// <summary>AUN-03 OAuth2AuthCode: authorize-URL или обмен code → token (§4.16).</summary>
[Block("AUN.OAuth2AuthCode", "1.0.0", Category = "AUN", DisplayName = "OAuth2 authorization code")]
public sealed class OAuth2AuthCodeBlock : IBlock
{
    public string TypeId => "AUN.OAuth2AuthCode";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (authUrl, tokenUrl, clientId, clientSecret, redirectUri)" },
            "mode": { "type": "string", "enum": ["authorizeUrl", "exchange"], "default": "authorizeUrl" },
            "code": { "type": "string", "title": "authorization_code (режим exchange, выражение)" },
            "state": { "type": "string" },
            "scope": { "type": "string" }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("AUN.OAuth2AuthCode: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var mode = ctx.Config.Get<string>("mode") ?? "authorizeUrl";
        var redirectUri = credential["redirectUri"] ?? "";
        var scope = ctx.Config.Get<string>("scope") ?? "";

        if (mode == "authorizeUrl")
        {
            var url = (credential["authUrl"] ?? "")
                + (credential["authUrl"]?.Contains('?') == true ? "&" : "?")
                + "response_type=code"
                + "&client_id=" + Uri.EscapeDataString(credential["clientId"] ?? "")
                + (redirectUri.Length == 0 ? "" : "&redirect_uri=" + Uri.EscapeDataString(redirectUri))
                + (scope.Length == 0 ? "" : "&scope=" + Uri.EscapeDataString(scope))
                + (ctx.Config.Get<string>("state") is { Length: > 0 } state
                    ? "&state=" + Uri.EscapeDataString(state)
                    : "");
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["authorizeUrl"] = url, ["state"] = ctx.Config.Get<string>("state") })],
            });
        }

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var code = engine.Interpolate(ctx.Config.Get<string>("code")
            ?? throw new InvalidOperationException("AUN.OAuth2AuthCode: config.code обязателен в режиме exchange"), ectx);

        using var client = ctx.Http.CreateClient("blocks");
        using var response = await client.PostAsync(
            credential["tokenUrl"],
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["client_id"] = credential["clientId"] ?? "",
                ["client_secret"] = credential["clientSecret"] ?? "",
                ["redirect_uri"] = redirectUri,
            }), ct);
        var payload = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"AUN.OAuth2AuthCode: token endpoint HTTP {(int)response.StatusCode}");

        var accessToken = JsonNode.Parse(payload)?["access_token"]?.ToString()
            ?? throw new InvalidOperationException("AUN.OAuth2AuthCode: в ответе нет access_token");
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["accessToken"] = accessToken,
                ["refreshToken"] = JsonNode.Parse(payload)?["refresh_token"]?.ToString(),
            })],
        });
    }
}

/// <summary>AUN-04 OidcSso: discovery .well-known/openid-configuration (§4.16).</summary>
[Block("AUN.OidcSso", "1.0.0", Category = "AUN", DisplayName = "OidcSso (discovery)")]
public sealed class OidcSsoBlock : IBlock
{
    public string TypeId => "AUN.OidcSso";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "issuer": { "type": "string", "title": "Базовый URL issuer (выражение)" },
            "timeoutMs": { "type": "integer", "default": 10000 }
          },
          "required": ["issuer"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var issuer = engine.Interpolate(ctx.Config.Get<string>("issuer")
            ?? throw new InvalidOperationException("AUN.OidcSso: config.issuer обязателен"), ectx)
            .TrimEnd('/');

        using var client = ctx.Http.CreateClient("blocks");
        var discovery = await client.GetStringAsync($"{issuer}/.well-known/openid-configuration", ct);
        var json = JsonNode.Parse(discovery)?.AsObject()
            ?? throw new InvalidOperationException("AUN.OidcSso: некорректный discovery-ответ");

        var expected = json["issuer"]?.ToString() ?? "";
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject
            {
                ["issuer"] = expected,
                ["issuerMatches"] = string.Equals(expected, issuer, StringComparison.Ordinal),
                ["authorizationEndpoint"] = json["authorization_endpoint"]?.ToString(),
                ["tokenEndpoint"] = json["token_endpoint"]?.ToString(),
                ["jwksUri"] = json["jwks_uri"]?.ToString(),
            })],
        });
    }
}

/// <summary>AUN-05 LdapAd: аутентификация LDAP/AD через ILdapProvider (§4.16).</summary>
[Block("AUN.LdapAd", "1.0.0", Category = "AUN", DisplayName = "LdapAd (LDAP/AD)")]
public sealed class LdapAdBlock(ILdapProvider ldap) : IBlock
{
    public string TypeId => "AUN.LdapAd";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "host": { "type": "string" },
            "port": { "type": "integer", "default": 389 },
            "baseDn": { "type": "string" },
            "userField": { "type": "string", "default": "user", "title": "Поле item с именем пользователя" },
            "passwordField": { "type": "string", "default": "password", "title": "Поле item с паролем" },
            "searchFilter": { "type": "string" }
          },
          "required": ["host", "baseDn"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var host = ctx.Config.Get<string>("host")
            ?? throw new InvalidOperationException("AUN.LdapAd: config.host обязателен");
        var baseDn = ctx.Config.Get<string>("baseDn")
            ?? throw new InvalidOperationException("AUN.LdapAd: config.baseDn обязателен");
        var port = ctx.Config.Get<int?>("port") ?? 389;
        var userField = ctx.Config.Get<string>("userField") ?? "user";
        var passwordField = ctx.Config.Get<string>("passwordField") ?? "password";

        var outputs = new List<Item>();
        var failures = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var username = item.Json[userField]?.ToString() ?? "";
            var password = item.Json[passwordField]?.ToString() ?? "";
            var result = await ldap.AuthenticateAsync(
                host, port, baseDn, username, password, ctx.Config.Get<string>("searchFilter"), ct);
            var enriched = item.WithJson(j =>
            {
                j["ldapAuthenticated"] = result.Authenticated;
                j["ldapDn"] = result.DistinguishedName;
                return j;
            });
            (result.Authenticated ? outputs : failures).Add(enriched);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = outputs,
            ["error"] = failures,
        });
    }
}
