using System.Security.Cryptography;
using System.Text.Json;
using FlowForge.Blocks;

namespace FlowForge.Credentials;

/// <summary>
/// Write-only хранилище учётных данных (§7, basic M1.2): значения шифруются AES-GCM at rest и
/// никогда не возвращаются API — только JIT-резолв по ссылке cred://{id} в момент исполнения блока.
/// Инстанс привязан к одному тенанту (multi-tenant хостинг и персистентность в PG — сервис в M1.3).
/// </summary>
public sealed class InMemoryCredentialHub(
    string tenantId = "default",
    CredentialHubOptions? options = null,
    IOAuth2TokenBroker? tokenBroker = null)
    : ICredentialResolver
{
    private const string RefPrefix = "cred://";
    private readonly byte[] _masterKey = options?.MasterKeyBase64 is { Length: > 0 } key
        ? Convert.FromBase64String(key)
        : RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<string, EncryptedCredential> _store = new(StringComparer.Ordinal);

    public string TenantId => tenantId;

    /// <summary>Создать/обновить кред. Значения далее недоступны на чтение — только резолв.</summary>
    public Task<CredentialDescriptor> UpsertAsync(
        string id,
        string kind,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ct.ThrowIfCancellationRequested();
        var payload = JsonSerializer.Serialize(fields);
        var cipher = AesGcmCipher.Encrypt(_masterKey, payload);
        var updatedAt = DateTimeOffset.UtcNow;
        lock (_store)
        {
            _store[Key(id)] = new EncryptedCredential(id, kind, cipher, updatedAt);
        }
        return Task.FromResult(new CredentialDescriptor(id, kind, updatedAt));
    }

    /// <summary>Список кредов тенанта — только идентификаторы и типы, без значений (write-only).</summary>
    public Task<IReadOnlyList<CredentialDescriptor>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_store)
        {
            IReadOnlyList<CredentialDescriptor> result = [..
                _store.Values
                    .OrderBy(c => c.Id, StringComparer.Ordinal)
                    .Select(c => new CredentialDescriptor(c.Id, c.Kind, c.UpdatedAt))];
            return Task.FromResult(result);
        }
    }

    public Task DeleteAsync(string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_store)
        {
            _store.Remove(Key(id));
        }
        return Task.CompletedTask;
    }

    /// <summary>JIT-резолв ссылки cred://{id} (§2, §7): значение появляется только здесь.
    /// Если у креда есть tokenUrl+clientId и настроен брокер — резолв обогащается
    /// accessToken (§7 OAuth2-брокер); ротация refresh-токена пишется назад в хранилище.</summary>
    public async Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(credentialRef)
            || !credentialRef.StartsWith(RefPrefix, StringComparison.Ordinal)
            || credentialRef.Length == RefPrefix.Length)
            throw new InvalidOperationException($"CredentialHub: некорректная ссылка: {credentialRef}");
        var id = credentialRef[RefPrefix.Length..];

        EncryptedCredential stored;
        lock (_store)
        {
            if (!_store.TryGetValue(Key(id), out stored!))
                throw new KeyNotFoundException($"CredentialHub: неизвестная ссылка {credentialRef}");
        }

        var json = AesGcmCipher.Decrypt(_masterKey, stored.Cipher);
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];

        if (tokenBroker is not null
            && fields.ContainsKey("tokenUrl") && fields.ContainsKey("clientId"))
        {
            var lease = await tokenBroker.ResolveTokenAsync(credentialRef, fields, ct);
            fields["accessToken"] = lease.AccessToken;
            if (lease.RefreshToken is { Length: > 0 }
                && !string.Equals(fields.GetValueOrDefault("refreshToken"), lease.RefreshToken, StringComparison.Ordinal))
            {
                // ротация (§7): новый refresh-токен хранится только в хабе
                fields["refreshToken"] = lease.RefreshToken;
                lock (_store)
                {
                    _store[Key(id)] = new EncryptedCredential(
                        id, stored.Kind,
                        AesGcmCipher.Encrypt(_masterKey, JsonSerializer.Serialize(fields)),
                        DateTimeOffset.UtcNow);
                }
            }
        }

        return new ResolvedCredential(credentialRef, stored.Kind, fields);
    }

    private string Key(string id) => tenantId + "/" + id;

    private sealed record EncryptedCredential(string Id, string Kind, byte[] Cipher, DateTimeOffset UpdatedAt);
}

/// <summary>AES-GCM шифрование at rest: nonce(12) || tag(16) || cipher.</summary>
public static class AesGcmCipher
{
    public static byte[] Encrypt(byte[] key, string plaintext)
    {
        var plain = System.Text.Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key);
        aes.Encrypt(nonce, plain, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    public static string Decrypt(byte[] key, byte[] package)
    {
        if (package.Length < 28)
            throw new InvalidOperationException("CredentialHub: повреждённый шифропакет");
        var nonce = package[..12];
        var tag = package[12..28];
        var cipher = package[28..];
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key);
        aes.Decrypt(nonce, cipher, tag, plain);
        return System.Text.Encoding.UTF8.GetString(plain);
    }
}
