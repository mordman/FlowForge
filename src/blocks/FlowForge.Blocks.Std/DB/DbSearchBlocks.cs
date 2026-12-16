using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-27 JsonbQuery: JSONB/JSON-операции (pg: ->>/ @>; sqlite: json_extract по json1) (§4.14).</summary>
[Block("DB.JsonbQuery", "1.0.0", Category = "DB", DisplayName = "JsonbQuery (JSONB/JSON)")]
public sealed class JsonbQueryBlock : IBlock
{
    public string TypeId => "DB.JsonbQuery";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "jsonColumn": { "type": "string" },
            "path": { "type": "string", "title": "Путь, напр. $.customer.inn" },
            "where": { "type": "string", "title": "Доп. условие на value (= @value)" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "maxRows": { "type": "integer", "default": 1000 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "jsonColumn", "path"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.JsonbQuery: config.table обязателен");
        var column = ctx.Config.Get<string>("jsonColumn")
            ?? throw new InvalidOperationException("DB.JsonbQuery: config.jsonColumn обязателен");
        var path = ctx.Config.Get<string>("path")
            ?? throw new InvalidOperationException("DB.JsonbQuery: config.path обязателен");
        var where = ctx.Config.Get<string>("where");
        var maxRows = Math.Max(1, ctx.Config.Get<int?>("maxRows") ?? 1_000);
        var dialect = DbDialectExtensions.DialectOf(provider);

        var jsonPath = path.StartsWith("$", StringComparison.Ordinal)
            ? "$" + path[1..].Replace(".", ".")
            : path;
        var extraction = dialect switch
        {
            DbDialect.Sqlite => $"json_extract({dialect.QuoteIdentifier(column)}, @path)",
            DbDialect.Postgres => $"({dialect.QuoteIdentifier(column)} #>> @path::text[])",
            _ => throw new NotSupportedException($"DB.JsonbQuery: провайдер {provider} не поддерживается"),
        };

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        command.CommandText = $"SELECT {extraction} AS value FROM {dialect.QuoteIdentifier(table)}"
            + (string.IsNullOrWhiteSpace(where) ? "" : " WHERE " + where)
            + $" LIMIT {maxRows}";
        var pathParameter = command.CreateParameter();
        pathParameter.ParameterName = "@path";
        pathParameter.Value = dialect == DbDialect.Sqlite ? jsonPath : path.TrimStart('$', '.');
        command.Parameters.Add(pathParameter);
        DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);

        var items = new List<Item>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            items.Add(new Item(new JsonObject { ["value"] = DbBlockSupport.ToJsonNode(reader.IsDBNull(0) ? null : reader.GetValue(0)) }));

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}

/// <summary>DB-28 FullTextSearch: полнотекстовый поиск (pg: tsvector/tsquery; sqlite: LIKE-фолбэк с пометкой метода) (§4.14).</summary>
[Block("DB.FullTextSearch", "1.0.0", Category = "DB", DisplayName = "FullTextSearch (полнотекст)")]
public sealed class FullTextSearchBlock : IBlock
{
    public string TypeId => "DB.FullTextSearch";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "table": { "type": "string" },
            "columns": { "type": "array", "items": { "type": "string" }, "title": "Колонки поиска" },
            "searchText": { "type": "string", "title": "Поисковая фраза" },
            "maxRows": { "type": "integer", "default": 100 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "table", "columns", "searchText"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var table = ctx.Config.Get<string>("table")
            ?? throw new InvalidOperationException("DB.FullTextSearch: config.table обязателен");
        var searchText = ctx.Config.Get<string>("searchText")
            ?? throw new InvalidOperationException("DB.FullTextSearch: config.searchText обязателен");
        var columns = (ctx.Config["columns"] as System.Text.Json.Nodes.JsonArray)?
            .Select(c => c?.ToString() ?? "").Where(c => c.Length > 0).ToList()
            ?? throw new InvalidOperationException("DB.FullTextSearch: config.columns обязателен");
        var maxRows = Math.Max(1, ctx.Config.Get<int?>("maxRows") ?? 100);
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var connection = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
        string method;
        if (dialect == DbDialect.Postgres)
        {
            method = "tsquery";
            var vector = string.Join(" || ' ' || ",
                columns.Select(c => $"to_tsvector('russian', {dialect.QuoteIdentifier(c)})"));
            command.CommandText = $"SELECT * FROM {dialect.QuoteIdentifier(table)} "
                + $"WHERE {vector} @@ plainto_tsquery('russian', @search) LIMIT {maxRows}";
        }
        else
        {
            method = "fallback-like";   // sqlite: честный LIKE-фолбэк, помечаем метод в выдаче
            var likes = string.Join(" OR ",
                columns.Select(c => $"{dialect.QuoteIdentifier(c)} LIKE @search"));
            command.CommandText = $"SELECT * FROM {dialect.QuoteIdentifier(table)} "
                + $"WHERE {likes} LIMIT {maxRows}";
        }

        var search = command.CreateParameter();
        search.ParameterName = "@search";
        search.Value = dialect == DbDialect.Postgres ? searchText : "%" + searchText + "%";
        command.Parameters.Add(search);

        var items = new List<Item>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new JsonObject { ["method"] = method };
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = DbBlockSupport.ToJsonNode(reader.IsDBNull(i) ? null : reader.GetValue(i));
            items.Add(new Item(row));
        }

        return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = items });
    }
}
