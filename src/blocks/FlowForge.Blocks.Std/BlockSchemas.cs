using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>JSON Schema конфигурации блока (§5.1) — форма в редакторе генерируется из неё.</summary>
internal static class BlockSchemas
{
    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
}
