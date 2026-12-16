using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-01 ReadCsv: CSV → по одному item на строку; автоопределение разделителя (§4.3).
/// M1.4: config.path (выражение) читает файл через IFileStorage (root-jail §4.1) — режим эталонных
/// сценариев; без path — CSV-текст в поле sourceField входного item. Ячейки, похожие на JSON
/// ([…]/[…]) — парсятся в структуры (диалект CSV+JSON эталона (а)).</summary>
[Block("ETL.ReadCsv", "1.0.0", Category = "ETL", DisplayName = "ReadCsv (CSV → items)")]
public sealed class ReadCsvBlock(IFileStorage files) : IBlock
{
    private static readonly ExpressionEngine Engine = new();

    public string TypeId => "ETL.ReadCsv";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "path": { "type": "string", "title": "Путь к файлу в хранилище (выражение)" },
            "sourceField": { "type": "string", "default": "text", "title": "Поле с CSV-текстом" },
            "hasHeader": { "type": "boolean", "default": true },
            "delimiter": { "type": "string", "default": "auto", "title": "Разделитель (авто/;/,/\\t/|)" },
            "encoding": { "type": "string", "default": "utf-8" }
          }
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var sourceField = ctx.Config.Get<string>("sourceField") ?? "text";
        var hasHeader = ctx.Config.Get<bool?>("hasHeader") ?? true;
        var configuredDelimiter = ctx.Config.Get<string>("delimiter") ?? "auto";

        string text;
        var pathTemplate = ctx.Config.Get<string>("path");
        if (!string.IsNullOrEmpty(pathTemplate))
        {
            var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
            var path = Engine.Interpolate(pathTemplate, ectx);
            await using var stream = await files.ReadAsync(path, ct);
            using var reader = new StreamReader(stream);
            text = await reader.ReadToEndAsync(ct);
        }
        else
        {
            var first = ctx.Input.Items.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"ETL.ReadCsv: нет входных items (поле '{sourceField}')");
            text = first.Json[sourceField]?.ToString()
                ?? throw new InvalidOperationException($"ETL.ReadCsv: поле '{sourceField}' пусто");
        }

        ct.ThrowIfCancellationRequested();
        var rows = Csv.Parse(text, Csv.ResolveDelimiter(configuredDelimiter, FirstLine(text)));
        var items = new List<Item>();

        if (hasHeader)
        {
            var headers = NormalizeHeaders(rows.Count > 0 ? rows[0] : new List<string>());
            for (var r = 1; r < rows.Count; r++)
            {
                ct.ThrowIfCancellationRequested();
                items.Add(new Item(RowObject(headers, rows[r])));
            }
        }
        else
        {
            for (var r = 0; r < rows.Count; r++)
            {
                ct.ThrowIfCancellationRequested();
                var obj = new JsonObject { ["row"] = r };
                var values = new JsonArray();
                foreach (var cell in rows[r]) values.Add(ParseCell(cell));
                obj["values"] = values;
                items.Add(new Item(obj));
            }
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }

    private static string FirstLine(string text)
    {
        var idx = text.IndexOf('\n');
        return idx < 0 ? text : text[..idx];
    }

    private static JsonNode? ParseCell(string cell)
    {
        var trimmed = cell.TrimStart();
        if (!trimmed.StartsWith('[') && !trimmed.StartsWith('{'))
            return JsonValue.Create(cell);
        try
        {
            return JsonNode.Parse(cell);
        }
        catch (System.Text.Json.JsonException)
        {
            return JsonValue.Create(cell);   // не JSON — оставляем строкой
        }
    }

    internal static JsonObject RowObject(IReadOnlyList<string> headers, IReadOnlyList<string> values)
    {
        var obj = new JsonObject();
        for (var i = 0; i < headers.Count; i++)
            obj[headers[i]] = i < values.Count ? ParseCell(values[i]) : null;
        return obj;
    }

    internal static IReadOnlyList<string> NormalizeHeaders(IReadOnlyList<string> header)
        => [.. header.Select(h => h.Trim())];
}
