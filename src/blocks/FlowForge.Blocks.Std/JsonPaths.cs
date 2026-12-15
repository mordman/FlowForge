using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>Точечные пути (a.b.0.c) по JsonObject — маппинг и присваивания полей (§4.3).</summary>
internal static class JsonPaths
{
    public static JsonNode? Get(JsonObject obj, string? path)
    {
        if (string.IsNullOrEmpty(path)) return obj;
        JsonNode? current = obj;
        foreach (var segment in path.Split('.'))
        {
            switch (current)
            {
                case null:
                    return null;
                case JsonObject o:
                    current = o.TryGetPropertyValue(segment, out var value) ? value : null;
                    break;
                case JsonArray a when int.TryParse(segment, out var index) && index >= 0 && index < a.Count:
                    current = a[index];
                    break;
                default:
                    return null;
            }
        }
        return current;
    }

    public static void Set(JsonObject obj, string path, JsonNode? value)
    {
        var segments = path.Split('.');
        var current = obj;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (current.TryGetPropertyValue(segments[i], out var next) && next is JsonObject nextObj)
            {
                current = nextObj;
            }
            else
            {
                nextObj = [];
                current[segments[i]] = nextObj;
                current = nextObj;
            }
        }
        current[segments[^1]] = value;
    }

    public static bool Remove(JsonObject obj, string path)
    {
        var segments = path.Split('.');
        var current = obj;
        foreach (var segment in segments[..^1])
        {
            if (current.TryGetPropertyValue(segment, out var next) && next is JsonObject nextObj)
                current = nextObj;
            else
                return false;
        }
        return current.Remove(segments[^1]);
    }
}
