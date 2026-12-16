using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>AUN-09 TotpMfa: RFC 6238 (TOTP, HMAC-SHA1/256, base32-секрет) (§4.16).</summary>
[Block("AUN.TotpMfa", "1.0.0", Category = "AUN", DisplayName = "TotpMfa (RFC 6238)")]
public sealed class TotpMfaBlock : IBlock
{
    public string TypeId => "AUN.TotpMfa";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "secretBase32": { "type": "string" },
            "mode": { "type": "string", "enum": ["generate", "verify"], "default": "generate" },
            "codeField": { "type": "string", "default": "code" },
            "stepSeconds": { "type": "integer", "default": 30 },
            "digits": { "type": "integer", "default": 6 },
            "algorithm": { "type": "string", "enum": ["sha1", "sha256"], "default": "sha1" },
            "timestamp": { "type": "string", "title": "Фиксация времени для тестов (выражение, ISO)" },
            "driftSteps": { "type": "integer", "default": 1, "title": "Допустимое окно ± шагов при verify" }
          },
          "required": ["secretBase32"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var secret = ctx.Config.Get<string>("secretBase32")
            ?? throw new InvalidOperationException("AUN.TotpMfa: config.secretBase32 обязателен");
        var mode = ctx.Config.Get<string>("mode") ?? "generate";
        var stepSeconds = Math.Max(1, ctx.Config.Get<int?>("stepSeconds") ?? 30);
        var digits = Math.Clamp(ctx.Config.Get<int?>("digits") ?? 6, 6, 8);
        var algorithm = ctx.Config.Get<string>("algorithm") ?? "sha1";

        var now = DateTimeOffset.UtcNow;
        if (ctx.Config.Get<string>("timestamp") is { Length: > 0 } stamp
            && DateTimeOffset.TryParse(stamp, out var fixedTime))
            now = fixedTime;

        if (mode == "generate")
        {
            var code = Compute(secret, now.ToUnixTimeSeconds() / stepSeconds, digits, algorithm);
            return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [.. ctx.Input.Items.Select(i => i.WithJson(j => j["code"] = code))],
            }));
        }

        var codeField = ctx.Config.Get<string>("codeField") ?? "code";
        var drift = Math.Max(0, ctx.Config.Get<int?>("driftSteps") ?? 1);
        var counter = now.ToUnixTimeSeconds() / stepSeconds;
        var valid = new List<Item>();
        var failures = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var code = item.Json[codeField]?.ToString() ?? "";
            var matched = false;
            for (var offset = -drift; offset <= drift && !matched; offset++)
                matched = FixedTimeEquals(code, Compute(secret, counter + offset, digits, algorithm));
            (matched ? valid : failures).Add(item.WithJson(j => j["totpValid"] = matched));
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = valid,
            ["error"] = failures,
        }));
    }

    internal static string Compute(string secretBase32, long counter, int digits, string algorithm)
    {
        var key = Base32Decode(secretBase32);
        using var hmac = algorithm == "sha256"
            ? new HMACSHA256(key)
            : (System.Security.Cryptography.HMAC)new HMACSHA1(key);
        var counterBytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian)
            Array.Reverse(counterBytes);
        var hash = hmac.ComputeHash(counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);
        var code = (binary % (long)Math.Pow(10, digits)).ToString(new string('0', digits)[..digits]);
        return code.PadLeft(digits, '0');
    }

    private static byte[] Base32Decode(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = 0;
        var value = 0;
        var output = new List<byte>();
        foreach (var c in base32.ToUpperInvariant().Where(char.IsLetterOrDigit))
        {
            var index = alphabet.IndexOf(c);
            if (index < 0)
                throw new InvalidOperationException("AUN.TotpMfa: секрет не base32");
            value = (value << 5) | index;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(value >> (bits - 8)));
                bits -= 8;
            }
        }

        return [.. output];
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        if (a.Length != b.Length)
            return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++)
            diff |= a[i] ^ b[i];
        return diff == 0;
    }
}
