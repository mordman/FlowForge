using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-02 WriteCsv: items → CSV. M1.4: config.path (выражение) — запись в IFileStorage
/// (режим эталона (а)); без path — CSV-текст в поле targetField входного item.</summary>
[Block("ETL.WriteCsv", "1.0.0", Category = "ETL", DisplayName = "WriteCsv (items → CSV)")]
public sealed class WriteCsvBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.WriteCsv";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь результата в хранилище (выражение)" },
            "delimiter": { "type": "string", "default": ",", "title": "Разделитель" },
            "includeHeader": { "type": "boolean", "default": true, "title": "Строка заголовков" },
            "columns": { "type": "array", "items": { "type": "string" }, "title": "Колонки (пусто = авто)" },
            "targetField": { "type": "string", "default": "csv", "title": "Поле результата (без path)" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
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
                foreach (var (key, _) in item.Json)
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

        var pathTemplate = ctx.Config.Get<string>("path");
        if (!string.IsNullOrEmpty(pathTemplate))
        {
            var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
            var path = Engine.Interpolate(pathTemplate, ectx);
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
            await files.WriteAsync(path, stream, ct);
            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject
                {
                    ["path"] = path,
                    ["rows"] = ctx.Input.Items.Count,
                })],
            });
        }

        var outItem = new JsonObject { [targetField] = sb.ToString() };
        return new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = [new Item(outItem)] });
    }

    internal static string CellOf(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        _ => node.ToJsonString(),
    };
}
