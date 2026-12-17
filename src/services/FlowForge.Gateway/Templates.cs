using System.Text.Json.Nodes;

namespace FlowForge.Gateway;


/// <summary>Шаблоны сценариев (§6): embedded-DSL, валидируются реестром при инстанциации.</summary>
internal sealed record TemplateEntry(string Id, string Title, string Description, JsonObject Dsl);

internal static class Templates
{
    private static readonly Lazy<IReadOnlyList<TemplateEntry>> All = new(Load);

    public static IReadOnlyList<TemplateEntry> List() => All.Value;

    private static IReadOnlyList<TemplateEntry> Load()
    {
        var assembly = typeof(Templates).Assembly;
        var entries = new List<TemplateEntry>();
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith("FlowForge.Gateway.Templates.", StringComparison.Ordinal)
                                 && n.EndsWith(".json", StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var dsl = JsonNode.Parse(stream)!.AsObject();
            var metadata = dsl["metadata"]!.AsObject();
            var id = name["FlowForge.Gateway.Templates.".Length..^5];
            entries.Add(new TemplateEntry(
                id,
                metadata["name"]?.ToString() ?? id,
                metadata["description"]?.ToString() ?? "",
                dsl));
        }
        return entries;
    }
}
