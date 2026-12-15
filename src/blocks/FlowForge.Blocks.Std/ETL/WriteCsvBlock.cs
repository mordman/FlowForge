using System.Text;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-02 WriteCsv: items → CSV-текст в поле targetField (§4.3).</summary>
[Block("ETL.WriteCsv", "1.0.0", Category = "ETL", DisplayName = "WriteCsv (items → CSV)")]
public sealed class WriteCsvBlock : IBlock
{
    public string TypeId => "ETL.WriteCsv";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "delimiter": { "type": "string", "default": ",", "title": "Разделитель" },
            "includeHeader": { "type": "boolean", "default": true, "title": "Строка заголовков" },
            "columns": { "type": "array", "items": { "type": "string" }, "title": "Колонки (пусто = авто)" },
            "targetField": { "type": "string", "default": "csv", "title": "Поле результата" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var delimiter = Csv.ResolveDelimiter(ctx.Config.Get<string>("delimiter") ?? ",", "");
        var includeHeader = ctx.Config.Get<bool?>("includeHeader") ?? true;
        var targetField = ctx.Config.Get<string>("targetField") ?? "csv";

        var columns = new List<string>();
        if (ctx.Config["columns"] is JsonArray configured)
            foreach (var column in configured)
                columns.Add(column?.ToString() ?? "");
        else
            foreach (var item in ctx.Input.Items)
                foreach (var key in item.Json.Keys)
                    if (!columns.Contains(key))
                        columns.Add(key);

        var sb = new StringBuilder();
        if (includeHeader && columns.Count > 0)
            sb.AppendLine(string.Join(delimiter, columns.Select(c => Csv.Escape(c, delimiter))));

        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var cells = columns.Select(c => Csv.Escape(CellOf(JsonPaths.Get(item.Json, c)), delimiter));
            sb.AppendLine(string.Join(delimiter, cells));
        }

        var outItem = new JsonObject { [targetField] = sb.ToString() };
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(outItem)] }));
    }

    internal static string CellOf(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        _ => node.ToJsonString(),
    };
}
