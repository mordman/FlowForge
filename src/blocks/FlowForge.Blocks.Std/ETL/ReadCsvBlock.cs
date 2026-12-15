using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-01 ReadCsv: CSV-текст → по одному item на строку; автоопределение разделителя (§4.3).</summary>
[Block("ETL.ReadCsv", "1.0.0", Category = "ETL", DisplayName = "ReadCsv (CSV → items)")]
public sealed class ReadCsvBlock : IBlock
{
    public string TypeId => "ETL.ReadCsv";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "sourceField": { "type": "string", "default": "text", "title": "Поле с CSV-текстом" },
            "delimiter": { "type": "string", "default": "auto", "title": "Разделитель: auto , ; tab |" },
            "hasHeader": { "type": "boolean", "default": true, "title": "Первая строка — заголовки" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var sourceField = ctx.Config.Get<string>("sourceField") ?? "text";
        var hasHeader = ctx.Config.Get<bool?>("hasHeader") ?? true;
        var configuredDelimiter = ctx.Config.Get<string>("delimiter") ?? "auto";

        var first = ctx.Input.Items.FirstOrDefault()
            ?? throw new InvalidOperationException("ETL.ReadCsv: нет входных items (поле '" + sourceField + "')");
        var text = first.Json[sourceField]?.ToString()
            ?? throw new InvalidOperationException("ETL.ReadCsv: поле '" + sourceField + "' пусто");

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
                foreach (var cell in rows[r]) values.Add(cell);
                obj["values"] = values;
                items.Add(new Item(obj));
            }
        }

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    private static string FirstLine(string text)
    {
        var index = text.IndexOf('\n');
        return index < 0 ? text : text[..index];
    }

    private static List<string> NormalizeHeaders(List<string> headerRow)
    {
        var headers = new List<string>();
        var seen = new Dictionary<string, int>();
        foreach (var raw in headerRow)
        {
            var name = string.IsNullOrWhiteSpace(raw) ? "col" + headers.Count : raw.Trim();
            if (seen.TryGetValue(name, out var count))
            {
                count++;
                seen[name] = count;
                name = name + "_" + count;
            }
            else
            {
                seen[name] = 1;
            }
            headers.Add(name);
        }
        return headers;
    }

    private static JsonObject RowObject(List<string> headers, List<string> row)
    {
        var obj = new JsonObject();
        for (var c = 0; c < headers.Count; c++)
            obj[headers[c]] = c < row.Count ? row[c] : null;
        return obj;
    }
}
