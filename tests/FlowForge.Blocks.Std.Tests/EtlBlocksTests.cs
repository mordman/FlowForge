using System.Text.Json.Nodes;
using FlowForge.Blocks.Std;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>ETL-блоки (§4.3): CSV, JSON, маппинг, фильтрация, SplitOut, Limit.</summary>
public sealed class EtlBlocksTests
{
    private static readonly ReadCsvBlock ReadCsv = new(new StubFiles());
    private static readonly WriteCsvBlock WriteCsv = new(new StubFiles());
    private static readonly ParseJsonBlock ParseJson = new();
    private static readonly BuildJsonBlock BuildJson = new();
    private static readonly MapFieldsBlock MapFields = new();
    private static readonly FilterRowsBlock FilterRows = new();
    private static readonly SetFieldsBlock SetFields = new();
    private static readonly SplitOutBlock SplitOut = new();
    private static readonly LimitBlock Limit = new();

    // ── ReadCsv ────────────────────────────────────────────────────────────────
    [Fact]
    public async Task ReadCsv_headers_and_rows()
    {
        var config = TestBlocks.Json("""{ "sourceField": "text" }""");
        var items = TestBlocks.Items("""{ "text": "name;qty\nalpha;1\nbeta;2" }""");

        var result = await ReadCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Equal(2, rows.Count);
        Assert.Equal("alpha", rows[0].Json["name"]!.ToString());
        Assert.Equal("1", rows[0].Json["qty"]!.ToString());
        Assert.Equal("beta", rows[1].Json["name"]!.ToString());
    }

    [Fact]
    public async Task ReadCsv_autodetects_comma_delimiter()
    {
        var config = TestBlocks.Json("""{ "delimiter": "auto" }""");
        var items = TestBlocks.Items("""{ "text": "a,b,c\n1,2,3" }""");

        var result = await ReadCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Single(rows);
        Assert.Equal("1", rows[0].Json["a"]!.ToString());
        Assert.Equal("3", rows[0].Json["c"]!.ToString());
    }

    [Fact]
    public async Task ReadCsv_quoted_field_with_delimiter_and_escaped_quotes()
    {
        var config = TestBlocks.Json("""{ "delimiter": "," }""");
        var items = TestBlocks.Items("""{ "text": "name,value\n\"Smith, John\",\"He said \"\"hi\"\"\"" }""");

        var result = await ReadCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Single(rows);
        Assert.Equal("Smith, John", rows[0].Json["name"]!.ToString());
        Assert.Equal("He said \"hi\"", rows[0].Json["value"]!.ToString());
    }

    [Fact]
    public async Task ReadCsv_without_header()
    {
        var config = TestBlocks.Json("""{ "hasHeader": false }""");
        var items = TestBlocks.Items("""{ "text": "x,y\n1,2\n3,4" }""");

        var result = await ReadCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Equal(3, rows.Count);
        Assert.Equal(0, (int)rows[0].Json["row"]!);
        Assert.Equal("x", rows[0].Json["values"]!.AsArray()[0]!.ToString());
    }

    [Fact]
    public async Task ReadCsv_missing_source_field_throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => ReadCsv.ExecuteAsync(TestBlocks.Ctx(TestBlocks.Json("{}"), TestBlocks.Items("""{ "other": "x" }""")),
                CancellationToken.None));
    }

    // ── WriteCsv (+ roundtrip) ────────────────────────────────────────────────
    [Fact]
    public async Task WriteCsv_with_header_and_roundtrip()
    {
        var config = TestBlocks.Json("""{ "delimiter": ";" }""");
        var items = TestBlocks.Items(
            """{ "name": "alpha", "qty": 1 }""",
            """{ "name": "beta", "qty": 2 }""");

        var csv = await WriteCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);
        var csvText = TestBlocks.Output(csv)[0].Json["csv"]!.ToString();
        Assert.StartsWith("name;qty", csvText);

        var roundtripItem = new JsonObject { ["text"] = csvText };
        var back = await ReadCsv.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "delimiter": ";" }"""), [new Item(roundtripItem)]),
            CancellationToken.None);

        var rows = TestBlocks.Output(back);
        Assert.Equal(2, rows.Count);
        Assert.Equal("alpha", rows[0].Json["name"]!.ToString());
        Assert.Equal("2", rows[1].Json["qty"]!.ToString());
    }

    [Fact]
    public async Task WriteCsv_escapes_delimiters_and_quotes()
    {
        var config = TestBlocks.Json("""{ "delimiter": "," }""");
        var items = TestBlocks.Items("""{ "name": "Smith, John", "qty": 1 }""");

        var result = await WriteCsv.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);
        var csv = TestBlocks.Output(result)[0].Json["csv"]!.ToString();

        Assert.Contains("\"Smith, John\"", csv);
    }

    // ── ParseJson ───────────────────────────────────────────────────────────────
    [Fact]
    public async Task ParseJson_replaces_item()
    {
        var config = TestBlocks.Json("""{ "sourceField": "text" }""");
        var items = TestBlocks.Items("""{ "text": "{ \"total\": 5 }" }""");

        var result = await ParseJson.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var parsed = TestBlocks.Output(result);
        Assert.Single(parsed);
        Assert.Equal(5, (int)parsed[0].Json["total"]!);
    }

    [Fact]
    public async Task ParseJson_array_is_boxed()
    {
        var config = TestBlocks.Json("""{ "sourceField": "text" }""");
        var items = TestBlocks.Items("""{ "text": "[1, 2]" }""");

        var result = await ParseJson.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var parsed = TestBlocks.Output(result);
        Assert.Single(parsed);
        Assert.Equal(2, parsed[0].Json["array"]!.AsArray().Count);
    }

    [Fact]
    public async Task ParseJson_target_field_mode()
    {
        var config = TestBlocks.Json("""{ "replaceItem": false, "targetField": "payload" }""");
        var items = TestBlocks.Items("""{ "text": "{ \"total\": 5 }", "keep": "me" }""");

        var result = await ParseJson.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var parsed = TestBlocks.Output(result);
        Assert.Single(parsed);
        Assert.Equal("me", parsed[0].Json["keep"]!.ToString());
        Assert.Equal(5, (int)parsed[0].Json["payload"]!.AsObject()["total"]!);
    }

    // ── BuildJson / MapFields / FilterRows ─────────────────────────────────────
    [Fact]
    public async Task BuildJson_template_with_expressions()
    {
        var config = TestBlocks.Json("""
            { "template": { "total": "={{ $json.price * $json.qty }}", "label": "Price: {{ $json.price }}" } }
            """);
        var items = TestBlocks.Items("""{ "price": 10, "qty": 5 }""");

        var result = await BuildJson.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var built = TestBlocks.Output(result);
        Assert.Single(built);
        Assert.Equal(50L, (long)built[0].Json["total"]!);
        Assert.Equal("Price: 10", built[0].Json["label"]!.ToString());
    }

    [Fact]
    public async Task MapFields_maps_and_expressions()
    {
        var config = TestBlocks.Json("""
            { "mappings": [
                { "from": "user.name", "to": "fullName" },
                { "expr": "={{ $json.user.age + 1 }}", "to": "nextAge" }
            ] }
            """);
        var items = TestBlocks.Items("""{ "user": { "name": "Ada", "age": 36 } }""");

        var result = await MapFields.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var mapped = TestBlocks.Output(result);
        Assert.Single(mapped);
        Assert.Equal("Ada", mapped[0].Json["fullName"]!.ToString());
        Assert.Equal(37L, (long)mapped[0].Json["nextAge"]!);
        Assert.False(mapped[0].Json.ContainsKey("user"));
    }

    [Fact]
    public async Task MapFields_keepUnmapped()
    {
        var config = TestBlocks.Json("""
            { "mappings": [{ "from": "a", "to": "x" }], "keepUnmapped": true }
            """);
        var items = TestBlocks.Items("""{ "a": 1, "b": 2 }""");

        var result = await MapFields.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var mapped = TestBlocks.Output(result);
        Assert.Single(mapped);
        Assert.Equal(1, (int)mapped[0].Json["x"]!);
        Assert.Equal(2, (int)mapped[0].Json["b"]!);
    }

    [Fact]
    public async Task FilterRows_filters_by_expression()
    {
        var config = TestBlocks.Json("""{ "condition": "={{ $json.amount > 100 }}" }""");
        var items = TestBlocks.Items(
            """{ "amount": 150 }""", """{ "amount": 50 }""", """{ "amount": 200 }""");

        var result = await FilterRows.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var kept = TestBlocks.Output(result);
        Assert.Equal(2, kept.Count);
    }

    // ── SetFields (§1.4 эталон) ────────────────────────────────────────────────
    [Fact]
    public async Task SetFields_set_rename_remove()
    {
        var config = TestBlocks.Json("""
            { "assignments": [
                { "to": "total", "expr": "={{ $json.price * $json.qty }}" },
                { "op": "rename", "from": "price", "to": "unitPrice" },
                { "op": "remove", "to": "qty" }
            ] }
            """);
        var items = TestBlocks.Items("""{ "price": 10, "qty": 5 }""");

        var result = await SetFields.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var set = TestBlocks.Output(result);
        Assert.Single(set);
        Assert.Equal(50L, (long)set[0].Json["total"]!);
        Assert.Equal(10L, (long)set[0].Json["unitPrice"]!);
        Assert.False(set[0].Json.ContainsKey("price"));
        Assert.False(set[0].Json.ContainsKey("qty"));
    }

    // ── SplitOut / Limit ────────────────────────────────────────────────────────
    [Fact]
    public async Task SplitOut_splits_array_with_lineage()
    {
        var config = TestBlocks.Json("""{ "field": "rows" }""");
        var items = TestBlocks.Items("""{ "rows": [ { "v": 1 }, { "v": 2 } ] }""");

        var result = await SplitOut.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var split = TestBlocks.Output(result);
        Assert.Equal(2, split.Count);
        Assert.Equal(1, (int)split[0].Json["v"]!);
        Assert.Contains(split[0].Lineage, l => l.BlockId == "block-1");
    }

    [Fact]
    public async Task SplitOut_passthrough_for_non_array()
    {
        var config = TestBlocks.Json("""{ "field": "rows" }""");
        var items = TestBlocks.Items("""{ "v": "scalar" }""");

        var result = await SplitOut.ExecuteAsync(TestBlocks.Ctx(config, items), CancellationToken.None);

        var split = TestBlocks.Output(result);
        Assert.Single(split);
        Assert.Equal("scalar", split[0].Json["v"]!.ToString());
    }

    [Fact]
    public async Task Limit_first_and_last()
    {
        var items = TestBlocks.Items("""{ "i": 1 }""", """{ "i": 2 }""", """{ "i": 3 }""");

        var first = await Limit.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "max": 2 }"""), items), CancellationToken.None);
        var last = await Limit.ExecuteAsync(
            TestBlocks.Ctx(TestBlocks.Json("""{ "max": 1, "keep": "last" }"""), items), CancellationToken.None);

        Assert.Equal(2, TestBlocks.Output(first).Count);
        Assert.Equal(3, (int)TestBlocks.Output(last)[0].Json["i"]!);
    }
    /// <summary>In-memory IFileStorage для path-режима ReadCsv/WriteCsv (M1.4).</summary>
    private sealed class StubFiles : IFileStorage
    {
        public string Root => "/";
        public Task<Stream> ReadAsync(string path, CancellationToken ct) => throw new FileNotFoundException(path);
        public Task WriteAsync(string path, Stream content, CancellationToken ct) => Task.CompletedTask;
        public Task CopyAsync(string f, string t, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(false);
        public Task AppendAsync(string path, Stream content, CancellationToken ct) => Task.CompletedTask;
        public Task MoveAsync(string fromPath, string toPath, CancellationToken ct) => Task.CompletedTask;
        public Task<FileEntry?> InfoAsync(string path, CancellationToken ct) => Task.FromResult<FileEntry?>(null);
        public Task CreateFolderAsync(string path, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<FileEntry>>([]);
    }

}
