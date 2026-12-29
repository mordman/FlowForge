using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>SEC-01 Hash: SHA-256/512 (+HMAC при ключе) (§4.17).</summary>
[Block("SEC.Hash", "1.0.0", Category = "SEC", DisplayName = "Hash (хэш)")]
public sealed class HashBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SEC.Hash";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "data": { "type": "string", "title": "Данные (выражение)" },
            "algorithm": { "type": "string", "enum": ["sha256", "sha512"], "default": "sha256" },
            "hmacKey": { "type": "string", "title": "Ключ HMAC (выражение; из $secrets/item)" },
            "targetField": { "type": "string", "default": "hash" }
          },
          "required": ["data"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var data = Engine.Interpolate(ctx.Config.Get<string>("data")
            ?? throw new InvalidOperationException("SEC.Hash: config.data обязателен"), ectx);
        var algorithm = ctx.Config.Get<string>("algorithm") ?? "sha256";
        var targetField = ctx.Config.Get<string>("targetField") ?? "hash";
        var hmacKey = ctx.Config.Get<string>("hmacKey") is { Length: > 0 } template
            ? Engine.Interpolate(template, ectx) : null;

        var bytes = Encoding.UTF8.GetBytes(data);
        string hex;
        if (hmacKey is not null)
        {
            using HMAC hmac = algorithm == "sha512"
                ? new HMACSHA512(Encoding.UTF8.GetBytes(hmacKey))
                : new HMACSHA256(Encoding.UTF8.GetBytes(hmacKey));
            hex = Convert.ToHexString(hmac.ComputeHash(bytes)).ToLowerInvariant();
        }
        else
        {
            var hash = algorithm == "sha512" ? SHA512.HashData(bytes) : SHA256.HashData(bytes);
            hex = Convert.ToHexString(hash).ToLowerInvariant();
        }

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = hex;
            json[targetField + "Algorithm"] = hmacKey is null ? algorithm : $"hmac-{algorithm}";
            items.Add(new Item(json));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}

/// <summary>SEC-02 AesEncrypt: AES-GCM; ключ base64 (32 байта) — из поля item
/// (кладут блоки секрета), IV случайный; вывод base64(iv‖cipher‖tag) (§4.17).</summary>
[Block("SEC.AesEncrypt", "1.0.0", Category = "SEC", DisplayName = "AesEncrypt (AES-GCM)")]
public sealed class AesEncryptBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SEC.AesEncrypt";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "data": { "type": "string", "title": "Открытый текст (выражение)" },
            "keyField": { "type": "string", "default": "aesKey", "title": "Поле item с base64-ключом (32Б)" },
            "targetField": { "type": "string", "default": "cipher" }
          },
          "required": ["data"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        return ProcessAsync(ctx, encrypt: true, ct);
    }

    internal static Task<BlockResult> ProcessAsync(BlockContext ctx, bool encrypt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var keyField = ctx.Config.Get<string>("keyField") ?? "aesKey";
        var sourceField = ctx.Config.Get<string>("sourceField") ?? "cipher";
        var targetField = ctx.Config.Get<string>("targetField") ?? (encrypt ? "cipher" : "plain");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var keyBytes = Convert.FromBase64String(
                item.Json[keyField]?.ToString()
                    ?? throw new InvalidOperationException($"AES: поле {keyField} обязательно (base64 32Б)"));
            if (keyBytes.Length != 32)
                throw new InvalidOperationException("ключ AES должен быть 32 байта (AES-256)");
            var payload = encrypt
                ? Encoding.UTF8.GetBytes(Engine.Interpolate(
                    ctx.Config.Get<string>("data")
                        ?? throw new InvalidOperationException("SEC.AesEncrypt: config.data обязателен"), ectx))
                : Convert.FromBase64String(item.Json[sourceField]?.ToString()
                    ?? throw new InvalidOperationException($"нет данных для расшифровки (поле {sourceField})"));

            byte[] result;
            if (encrypt)
            {
                var iv = RandomNumberGenerator.GetBytes(12);
                var cipher = AesGcmEncrypt(keyBytes, iv, payload, out var tag);
                result = [.. iv, .. cipher, .. tag];
            }
            else
            {
                var iv = payload[..12];
                var tag = payload[^16..];
                var cipher = payload[12..^16];
                result = AesGcmDecrypt(keyBytes, iv, cipher, tag);
            }

            var json = item.Json.DeepClone().AsObject();
            json[targetField] = encrypt
                ? Convert.ToBase64String(result)
                : Encoding.UTF8.GetString(result);
            items.Add(new Item(json));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    private static byte[] AesGcmEncrypt(byte[] key, byte[] iv, byte[] plain, out byte[] tag)
    {
        var cipher = new byte[plain.Length];
        tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(iv, plain, cipher, tag);
        return cipher;
    }

    private static byte[] AesGcmDecrypt(byte[] key, byte[] iv, byte[] cipher, byte[] tag)
    {
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, 16);
        try
        {
            aes.Decrypt(iv, cipher, tag, plain);
            return plain;
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("AES-GCM: неверный ключ или повреждённые данные");
        }
    }
}

/// <summary>SEC-03 AesDecrypt: см. AesEncrypt (общая реализация AES-GCM).</summary>
[Block("SEC.AesDecrypt", "1.0.0", Category = "SEC", DisplayName = "AesDecrypt (AES-GCM)")]
public sealed class AesDecryptBlock : IBlock
{
    public string TypeId => "SEC.AesDecrypt";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "keyField": { "type": "string", "default": "aesKey" },
            "sourceField": { "type": "string", "default": "cipher", "title": "Поле с base64 iv‖cipher‖tag" },
            "targetField": { "type": "string", "default": "plain" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
        => AesEncryptBlock.ProcessAsync(ctx, encrypt: false, ct);
}

/// <summary>SEC-04 RsaSign: подпись SHA-256 PKCS#1 приватным ключом (PEM, поле item) (§4.17).</summary>
[Block("SEC.RsaSign", "1.0.0", Category = "SEC", DisplayName = "RsaSign (подпись)")]
public sealed class RsaSignBlock : IBlock
{
    public string TypeId => "SEC.RsaSign";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "data": { "type": "string", "title": "Данные (выражение)" },
            "privateKeyField": { "type": "string", "default": "rsaPrivatePem",
                                  "title": "Поле item с PEM-ключом" },
            "targetField": { "type": "string", "default": "signature" }
          },
          "required": ["data"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var data = Engine.Interpolate(ctx.Config.Get<string>("data")
            ?? throw new InvalidOperationException("SEC.RsaSign: config.data обязателен"), ectx);
        var keyField = ctx.Config.Get<string>("privateKeyField") ?? "rsaPrivatePem";
        var targetField = ctx.Config.Get<string>("targetField") ?? "signature";

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var pem = item.Json[keyField]?.ToString()
                ?? throw new InvalidOperationException($"SEC.RsaSign: поле {keyField} обязательно (PEM)");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            var signature = rsa.SignData(
                Encoding.UTF8.GetBytes(data), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = Convert.ToBase64String(signature);
            items.Add(new Item(json));
        }
        await Task.CompletedTask;
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }

    private static readonly ExpressionEngine Engine = new();
}

/// <summary>SEC-05 RsaVerify: проверка подписи публичным ключом (PEM, поле item) (§4.17).</summary>
[Block("SEC.RsaVerify", "1.0.0", Category = "SEC", DisplayName = "RsaVerify (проверка)")]
public sealed class RsaVerifyBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SEC.RsaVerify";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "data": { "type": "string", "title": "Данные (выражение)" },
            "signatureField": { "type": "string", "default": "signature" },
            "publicKeyField": { "type": "string", "default": "rsaPublicPem" },
            "targetField": { "type": "string", "default": "signatureValid" }
          },
          "required": ["data"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var data = Engine.Interpolate(ctx.Config.Get<string>("data")
            ?? throw new InvalidOperationException("SEC.RsaVerify: config.data обязателен"), ectx);
        var signatureField = ctx.Config.Get<string>("signatureField") ?? "signature";
        var keyField = ctx.Config.Get<string>("publicKeyField") ?? "rsaPublicPem";
        var targetField = ctx.Config.Get<string>("targetField") ?? "signatureValid";

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var pem = item.Json[keyField]?.ToString()
                ?? throw new InvalidOperationException($"SEC.RsaVerify: поле {keyField} обязательно (PEM)");
            var signature = item.Json[signatureField]?.ToString()
                ?? throw new InvalidOperationException($"SEC.RsaVerify: поле {signatureField} обязательно");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            var valid = rsa.VerifyData(
                Encoding.UTF8.GetBytes(data), Convert.FromBase64String(signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = valid;
            items.Add(new Item(json));
        }
        await Task.CompletedTask;
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>SEC-06 GetSecret: значение секрета из vault по пути (§4.17, §7).
/// Ключи vault-токенов — в CredentialHub. B1 (аудит 2026-12-29): значение НЕ сериализуется
/// в outputs (NodeRunState → block_results в БД + тело вебхука в lastNode-режиме) — в item
/// остаётся редакт-маркер, само значение уходит только в runtime-переменную targetField
/// (читается в выражениях как $vars.{targetField}).</summary>
[Block("SEC.GetSecret", "1.0.0", Category = "SEC", DisplayName = "GetSecret (vault)")]
public sealed class GetSecretBlock(IVaultClient vault) : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "SEC.GetSecret";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь секрета (выражение)" },
            "field": { "type": "string", "default": "value", "title": "Поле секрета" },
            "targetField": { "type": "string", "default": "secret" }
          },
          "required": ["path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var path = Engine.Interpolate(ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("SEC.GetSecret: config.path обязателен"), ectx);
        var field = ctx.Config.Get<string>("field") ?? "value";
        var targetField = ctx.Config.Get<string>("targetField") ?? "secret";

        var secret = await vault.GetSecretAsync(path, ct);
        if (!secret.Fields.TryGetValue(field, out var value))
            throw new KeyNotFoundException(
                $"SEC.GetSecret: в секрете {path} нет поля {field} (есть: {string.Join(", ", secret.Fields.Keys)})");

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            // B1 (аудит 2026-12-29): значение секрета не сериализуется в outputs (NodeRunState →
            // block_results в БД + тело вебхука в lastNode-режиме) — в item остаётся редакт-маркер;
            // само значение уходит только в runtime-переменную targetField ($vars.{targetField})
            json[targetField] = $"[REDACTED:{targetField}]";
            items.Add(new Item(json));
        }
        ctx.Vars.Set(targetField, value, "run");
        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>SEC-07 MaskData: маскирование ПДн (§4.17): известные типы
/// (email/phone/inn/card) в полях item + custom-паттерны; полный/частичный режим.</summary>
[Block("SEC.MaskData", "1.0.0", Category = "SEC", DisplayName = "MaskData (маскирование)")]
public sealed class MaskDataBlock : IBlock
{
    public string TypeId => "SEC.MaskData";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "fields": { "type": "array", "items": { "type": "string" },
                        "title": "Поля item (email/phone/inn/card/любое — автоопределение)" },
            "mode": { "type": "string", "enum": ["auto", "full"], "default": "auto",
                      "title": "auto — частичная маска, full — звёздочки целиком" },
            "custom": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "pattern": { "type": "string", "title": "Regex" },
                  "replacement": { "type": "string", "default": "***" }
                },
                "required": ["pattern"]
              }
            }
          },
          "required": ["fields"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var fields = (ctx.Config.Get<JsonArray?>("fields") ?? []).Select(f => f?.ToString() ?? "").ToList();
        if (fields.Count == 0)
            throw new InvalidOperationException("SEC.MaskData: config.fields пуст");
        var full = ctx.Config.Get<string>("mode") == "full";
        var custom = (ctx.Config.Get<JsonArray?>("custom") ?? []).Select(c => c!.AsObject()).ToList();

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            var json = item.Json.DeepClone().AsObject();
            foreach (var field in fields)
            {
                var value = json[field]?.ToString();
                if (string.IsNullOrEmpty(value)) continue;
                json[field] = Mask(value, full, custom);
            }
            items.Add(new Item(json));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    internal static string Mask(string value, bool full, List<JsonObject> custom)
    {
        if (full) return new string('*', value.Length);
        // частичные маски: email a***@domain, телефон +7(***)***-**-XX, ИНН 12 цифр → **
        if (Regex.IsMatch(value, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") && value.Contains('@'))
        {
            var parts = value.Split('@');
            return $"{parts[0][0]}***@{parts[1]}";
        }
        // телефоны/ИНН/СНИЛС/карты — любые 10-19 цифр: 3 первых + *** + 2 последних
        if (Regex.IsMatch(value, @"^\+?\d{10,19}$"))
            return value.Length <= 4
                ? new string('*', value.Length)
                : $"{value[..3]}***{value[^2..]}";
        foreach (var rule in custom)
        {
            var pattern = (string?)rule["pattern"]
                ?? throw new InvalidOperationException("SEC.MaskData: custom.pattern обязателен");
            var replacement = (string?)rule["replacement"] ?? "***";
            value = Regex.Replace(value, pattern, replacement);
        }
        return value;
    }
}
