// Pin data (§6 «Режим Тест с закреплёнными данными»): только тест-превью,
// прод-запуски не затрагивает. Хранилище абстрагировано (memory — тесты, файл — приложение).
using System.Text.Json;

namespace FlowForge.ClientCore;

public interface IPinStore
{
    IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Load(string workflowId);
    void Save(string workflowId, IReadOnlyDictionary<string, List<Dictionary<string, object?>>> data);
    void Clear(string workflowId);
}

public sealed class InMemoryPinStore : IPinStore
{
    private readonly Dictionary<string, IReadOnlyDictionary<string, List<Dictionary<string, object?>>>> _store = [];

    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Load(string workflowId)
        => _store.TryGetValue(workflowId, out var value)
            ? new Dictionary<string, List<Dictionary<string, object?>>>(value)
            : new Dictionary<string, List<Dictionary<string, object?>>>();

    public void Save(string workflowId, IReadOnlyDictionary<string, List<Dictionary<string, object?>>> data)
        => _store[workflowId] = data;

    public void Clear(string workflowId) => _store.Remove(workflowId);
}

public sealed class FilePinStore(string directory) : IPinStore
{
    private string PathFor(string workflowId) => Path.Combine(directory, $"pin-{workflowId}.json");

    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Load(string workflowId)
    {
        try
        {
            if (!File.Exists(PathFor(workflowId))) return new Dictionary<string, List<Dictionary<string, object?>>>();
            return JsonSerializer.Deserialize<Dictionary<string, List<Dictionary<string, object?>>>>(
                File.ReadAllText(PathFor(workflowId))) ?? new Dictionary<string, List<Dictionary<string, object?>>>();
        }
        catch
        {
            return new Dictionary<string, List<Dictionary<string, object?>>>();
        }
    }

    public void Save(string workflowId, IReadOnlyDictionary<string, List<Dictionary<string, object?>>> data)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PathFor(workflowId), JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Clear(string workflowId)
    {
        try { File.Delete(PathFor(workflowId)); } catch { /* нет файла — ок */ }
    }
}

public static class PinStoreExtensions
{
    // Контекст предпросмотра выражения узла: ручной pin узла → {}
    public static Dictionary<string, object?> PreviewContext(
        this IPinStore store, string workflowId, string nodeId)
    {
        var pins = store.Load(workflowId);
        return pins.TryGetValue(nodeId, out var items) && items.Count > 0
            ? items[0]
            : [];
    }
}
