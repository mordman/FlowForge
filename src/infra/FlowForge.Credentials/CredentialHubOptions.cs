namespace FlowForge.Credentials;

/// <summary>Настройки CredentialHub (§7).</summary>
public sealed class CredentialHubOptions
{
    /// <summary>Мастер-ключ (base64, 32 байта). Пусто — эфемерный ключ (dev: значения живут до рестарта).</summary>
    public string? MasterKeyBase64 { get; set; }
}
