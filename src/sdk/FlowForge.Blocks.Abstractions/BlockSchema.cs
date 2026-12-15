using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks;

/// <summary>JSON Schema параметров блока; форма в редакторе генерируется из неё (§5.1).</summary>
public sealed record BlockSchema(
    string TypeId,
    string Version,
    JsonObject Json)
{
    /// <summary>Схема из встроенного ресурса СБОРКИ ВЫЗЫВАЮЩЕГО БЛОКА (напр. "CUSTOM.InnValidator.schema.json") —
    /// так блоки внешних пакетов (§5.4) несут свои схемы в своих сборках.</summary>
    public static BlockSchema FromResource(string resourceId, string version = "1.0.0")
    {
        var frame = new StackTrace(1, fNeedFileInfo: false).GetFrame(0);
        var asm = frame?.GetMethod()?.DeclaringType?.Assembly ?? typeof(BlockSchema).Assembly;
        var resourceName = $"{asm.GetName().Name}.{resourceId}";
        using var stream = asm.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded schema not found: {resourceName}");
        using var reader = new StreamReader(stream);
        var node = JsonNode.Parse(reader.ReadToEnd()) as JsonObject
            ?? throw new InvalidOperationException($"Schema is not a JSON object: {resourceId}");
        return new BlockSchema(resourceId.Replace(".schema.json", ""), version, node);
    }
}
