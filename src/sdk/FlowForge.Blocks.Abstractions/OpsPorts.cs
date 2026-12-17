using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Vault для SEC.GetSecret (§4.17): чтение секрета по пути.
/// Реализация — HttpVaultClient (HashiCorp-стиль); тесты — фейк.</summary>
public interface IVaultClient
{
    Task<VaultSecret> GetSecretAsync(string path, CancellationToken ct = default);
}

/// <summary>Секрет из vault: поля (обычно поле "value").</summary>
public sealed record VaultSecret(string Path, IReadOnlyDictionary<string, string> Fields);

/// <summary>Метрики платформы для OPS.Metric (§11.1): счётчик/гейдж/гистограмма
/// с тегами. Реализация — InMemoryMetrics (dev/тесты); OpenTelemetry — M5.2.</summary>
public interface IMetricsRecorder
{
    void Increment(string name, double delta = 1, IReadOnlyDictionary<string, string>? tags = null);

    void Gauge(string name, double value, IReadOnlyDictionary<string, string>? tags = null);

    void Observe(string name, double value, IReadOnlyDictionary<string, string>? tags = null);

    JsonObject Snapshot();
}
