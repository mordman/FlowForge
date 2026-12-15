using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>Типизированное чтение конфига блока (§5.2: ctx.Config.Get&lt;string&gt;("field")).</summary>
public static class JsonObjectExtensions
{
    /// <summary>Значение по ключу, десериализованное в T; отсутствует/null → default.</summary>
    public static T? Get<T>(this JsonObject obj, string key)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return obj.TryGetPropertyValue(key, out var node) ? node.Deserialize<T>() : default;
    }
}
