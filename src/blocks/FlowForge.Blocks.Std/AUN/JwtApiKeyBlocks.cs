using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace FlowForge.Blocks.Std;

/// <summary>AUN-06 JwtIssue: выпуск JWT (HS256, секрет из CredentialHub) (§4.16).</summary>
[Block("AUN.JwtIssue", "1.0.0", Category = "AUN", DisplayName = "JwtIssue (выпуск)")]
public sealed class JwtIssueBlock : IBlock
{
    public string TypeId => "AUN.JwtIssue";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (secret, issuer, audience)" },
            "subject": { "type": "string", "title": "Sub (выражение, из item)" },
            "claims": { "type": "object", "additionalProperties": { "type": "string" } },
            "expiryMinutes": { "type": "integer", "default": 30 }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("AUN.JwtIssue: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var secret = credential["secret"]
            ?? throw new InvalidOperationException("AUN.JwtIssue: в креде нет secret");

        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = credential["issuer"],
            Audience = credential["audience"],
            Subject = new ClaimsIdentity(BuildClaims(ctx, engine, ectx)),
            Expires = DateTime.UtcNow.AddMinutes(Math.Max(1, ctx.Config.Get<int?>("expiryMinutes") ?? 30)),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256),
        };

        var handler = new JsonWebTokenHandler();
        var token = handler.CreateToken(descriptor);
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j => j["token"] = token))],
        });
    }

    private static List<Claim> BuildClaims(
        BlockContext ctx, ExpressionEngine engine, ExpressionContext ectx)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub,
                ctx.Config.Get<string>("subject") is { Length: > 0 } subjectTemplate
                    ? engine.Interpolate(subjectTemplate, ectx)
                    : "user"),
        };
        if (ctx.Config["claims"] is JsonObject extra)
            foreach (var kv in extra)
            {
                var raw = kv.Value is JsonValue value && value.TryGetValue<string>(out var template)
                    ? engine.Interpolate(template, ectx)
                    : kv.Value?.ToString() ?? "";
                claims.Add(new Claim(kv.Key, raw));
            }

        return claims;
    }
}

/// <summary>AUN-07 JwtValidate: проверка подписи/срока JWT (§4.16).</summary>
[Block("AUN.JwtValidate", "1.0.0", Category = "AUN", DisplayName = "JwtValidate (проверка)")]
public sealed class JwtValidateBlock : IBlock
{
    public string TypeId => "AUN.JwtValidate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "credential": { "type": "string", "title": "cred:// (secret, issuer, audience)" },
            "tokenField": { "type": "string", "default": "token" }
          },
          "required": ["credential"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("AUN.JwtValidate: config.credential обязателен");
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var secret = credential["secret"]
            ?? throw new InvalidOperationException("AUN.JwtValidate: в креде нет secret");
        var tokenField = ctx.Config.Get<string>("tokenField") ?? "token";

        var handler = new JsonWebTokenHandler();
        var parameters = new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
            ValidIssuer = credential["issuer"],
            ValidAudience = credential["audience"],
            ValidateIssuer = credential["issuer"] is { Length: > 0 },
            ValidateAudience = credential["audience"] is { Length: > 0 },
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        var valid = new List<Item>();
        var invalid = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var token = item.Json[tokenField]?.ToString() ?? "";
            ClaimsPrincipal? principal = null;
            string? error = null;
            try
            {
                var result = handler.ValidateToken(token, parameters);
                principal = result.IsValid ? new ClaimsPrincipal(result.ClaimsIdentity) : null;
                if (!result.IsValid)
                    error = "токен невалиден";
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            var enriched = item.WithJson(j =>
            {
                j["jwtValid"] = principal is not null;
                if (error is not null)
                    j["jwtError"] = error;
                return j;
            });
            (principal is not null ? valid : invalid).Add(enriched);
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = valid,
            ["error"] = invalid,
        });
    }
}

/// <summary>AUN-08 ApiKey: генерация/проверка ключей (префикс + sha256, timing-safe) (§4.16).</summary>
[Block("AUN.ApiKey", "1.0.0", Category = "AUN", DisplayName = "ApiKey (ключи)")]
public sealed class ApiKeyBlock : IBlock
{
    public string TypeId => "AUN.ApiKey";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["generate", "verify"], "default": "generate" },
            "prefix": { "type": "string", "default": "ff" },
            "keyField": { "type": "string", "default": "apiKey" },
            "hashField": { "type": "string", "default": "apiKeyHash" },
            "entropy": { "type": "integer", "default": 32, "title": "Байт случайности" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var mode = ctx.Config.Get<string>("mode") ?? "generate";
        var keyField = ctx.Config.Get<string>("keyField") ?? "apiKey";
        var hashField = ctx.Config.Get<string>("hashField") ?? "apiKeyHash";

        if (mode == "generate")
        {
            var prefix = ctx.Config.Get<string>("prefix") ?? "ff";
            var entropy = Math.Max(16, ctx.Config.Get<int?>("entropy") ?? 32);
            var key = prefix + "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(entropy)).ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
            return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j =>
                {
                    j[keyField] = key;
                    j[hashField] = hash;
                    return j;
            }))],
            }));
        }

        var outputs = new List<Item>();
        var failures = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var key = item.Json[keyField]?.ToString() ?? "";
            var expectedHash = item.Json[hashField]?.ToString() ?? "";
            var actualHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
            var match = FixedTimeEquals(actualHash, expectedHash);
            (match ? outputs : failures).Add(item.WithJson(j => j["apiKeyValid"] = match));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = outputs,
            ["error"] = failures,
        }));

        static bool FixedTimeEquals(string a, string b)
        {
            if (a.Length != b.Length)
                return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
