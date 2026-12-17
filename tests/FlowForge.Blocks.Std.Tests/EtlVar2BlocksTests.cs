using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Blocks.Std.Tests;
using FlowForge.Expressions;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M5.1a — ETL 9 + VAR 2 (§4.3, §4.6).</summary>
public sealed class EtlVar2BlocksTests
{
    private static Item J(string json) => new(JsonNode.Parse(json)!.AsObject());

    [Fact]
    public async Task ParseXml_parses_attributes_repeats_and_xpath()
    {
        var result = await new ParseXmlBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["xmlField"] = "payload",
            ["xpath"] = "/order/items/item",
            ["targetField"] = "parsed",
        }, items:
        [
            J("""{ "payload": "<order id='7'><items><item sku='A'>5</item><item sku='B'>3</item></items></order>" }"""),
        ]), CancellationToken.None);

        var parsed = result.Ports["main"].Single().Json["parsed"]!.AsArray();
        Assert.Equal(2, parsed.Count);
        Assert.Equal("A", (string?)parsed[0]!["@sku"]!);
        Assert.Equal("5", (string?)parsed[0]!["#text"]!);
    }

    [Fact]
    public async Task XsltTransform_applies_template()
    {
        var result = await new XsltTransformBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["xslt"] = """
                <xsl:stylesheet version='1.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'>
                  <xsl:template match='/'><total><xsl:value-of select='sum(/items/item/@qty)'/></total></xsl:template>
                </xsl:stylesheet>
                """,
            ["xmlField"] = "xml",
            ["targetField"] = "total",
        }, items: [J("""{ "xml": "<items><item qty='2'/><item qty='3'/></items>" }""")]),
            CancellationToken.None);

        Assert.Contains("<total>5</total>",
            (string?)result.Ports["main"].Single().Json["total"]!);
    }

    [Fact]
    public async Task SortRows_sorts_by_expression()
    {
        var block = new SortRowsBlock();
        var config = new JsonObject { ["key"] = "={{ $json.qty }}", ["order"] = "desc" };
        var items = new[] { J("""{ "qty": 3 }"""), J("""{ "qty": 10 }"""), J("""{ "qty": 1 }""") };
        var result = await block.ExecuteAsync(TestBlocks.Ctx(config, items: items), CancellationToken.None);

        var ordered = result.Ports["main"].Select(i => (int)i.Json["qty"]!).ToList();
        Assert.Equal([10, 3, 1], ordered);
    }

    [Fact]
    public async Task Aggregate_groups_and_measures()
    {
        var result = await new AggregateBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["groupBy"] = new JsonArray("={{ $json.region }}"),
            ["measures"] = new JsonArray(
                new JsonObject { ["name"] = "total", ["op"] = "sum", ["expr"] = "={{ $json.amount }}" },
                new JsonObject { ["name"] = "cnt", ["op"] = "count" },
                new JsonObject { ["name"] = "avgAmount", ["op"] = "avg", ["expr"] = "={{ $json.amount }}" }),
        }, items:
        [
            J("""{ "region": "east", "amount": 10 }"""),
            J("""{ "region": "west", "amount": 5 }"""),
            J("""{ "region": "east", "amount": 30 }"""),
        ]), CancellationToken.None);

        var groups = result.Ports["main"].ToDictionary(g => (string?)g.Json["region"]!);
        Assert.Equal(2, groups.Count);
        Assert.Equal(40, (double)groups["east"].Json["total"]!);
        Assert.Equal(2, (int)groups["east"].Json["cnt"]!);
        Assert.Equal(20, (double)groups["east"].Json["avgAmount"]!);
        Assert.Equal(1, (int)groups["west"].Json["cnt"]!);
    }

    [Fact]
    public async Task JoinDatasets_inner_left_and_lookup()
    {
        var vars = new VariableScope();
        vars.Set("right", JsonNode.Parse(
            """[{"id":"a","city":"Тверь"},{"id":"b","city":"Казань"}]""")!.AsArray(), "run");

        var config = new JsonObject
        {
            ["mode"] = "left",
            ["leftKey"] = "={{ $json.code }}",
            ["rightExpr"] = "={{ $vars.right }}",
            ["rightKey"] = "={{ $json.id }}",
        };
        var result = await new JoinDatasetsBlock().ExecuteAsync(
            TestBlocks.Ctx(config, items: [J("""{ "code": "a" }"""), J("""{ "code": "zz" }""")], vars: vars),
            CancellationToken.None);
        var joined = result.Ports["main"];
        Assert.Equal(2, joined.Count);   // left: a → matched, zz → без пары
        Assert.Equal("Тверь", (string?)joined[0].Json["city"]!);
        Assert.False(joined[1].Json.ContainsKey("city"));

        config["mode"] = "inner";
        var inner = (await new JoinDatasetsBlock().ExecuteAsync(
            TestBlocks.Ctx(config, items: [J("""{ "code": "a" }"""), J("""{ "code": "zz" }""")], vars: vars),
            CancellationToken.None)).Ports["main"];
        Assert.Single(inner);
    }

    [Fact]
    public async Task UnionDatasets_merges_and_dedupes()
    {
        var vars = new VariableScope();
        vars.Set("other", JsonNode.Parse("""[{"v":3},{"v":1}]""")!.AsArray(), "run");
        var config = new JsonObject { ["otherExpr"] = "={{ $vars.other }}", ["dedupe"] = true };
        var result = await new UnionDatasetsBlock().ExecuteAsync(TestBlocks.Ctx(config,
            items: [J("""{ "v": 1 }"""), J("""{ "v": 2 }""")], vars: vars), CancellationToken.None);

        var values = result.Ports["main"].Select(i => (int)i.Json["v"]!).OrderBy(v => v).ToList();
        Assert.Equal([1, 2, 3], values);   // дубль 1 удалён
    }

    [Fact]
    public async Task ConditionalSplit_routes_by_first_matching_rule()
    {
        var result = await new ConditionalSplitBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["rules"] = new JsonArray(
                new JsonObject { ["port"] = "big", ["condition"] = "={{ $json.n >= 100 }}" },
                new JsonObject { ["port"] = "small", ["condition"] = "={{ $json.n < 100 }}" }),
        }, items: [J("""{ "n": 500 }"""), J("""{ "n": 1 }"""), J("""{ "n": 100 }""")]),
            CancellationToken.None);

        Assert.Equal(2, result.Ports["big"].Count);   // 500 и 100 — оба >= 100
        Assert.Single(result.Ports["small"]);
        Assert.Equal(500, (int)result.Ports["big"][0].Json["n"]!);
    }

    [Fact]
    public async Task ValidateSchema_splits_valid_and_invalid_with_reasons()
    {
        var result = await new ValidateSchemaBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["schema"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("id", "email"),
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["email"] = new JsonObject { ["type"] = "string", ["pattern"] = "^.+@.+$" },
                },
            },
        }, items:
        [
            J("""{ "id": 7, "email": "a@b.ru" }"""),
            J("""{ "id": 0, "email": "не-почта" }"""),
            J("""{ "id": 1 }"""),
        ]), CancellationToken.None);

        Assert.Single(result.Ports["valid"]);
        var invalid = result.Ports["invalid"];
        Assert.Equal(2, invalid.Count);
        var errors = invalid[0].Json["schemaErrors"]!.AsArray();
        Assert.Equal(2, errors.Count);   // минимум 1 + pattern
        Assert.Contains(errors, e => e?.ToString()?.Contains("id") == true);
    }

    [Fact]
    public async Task HtmlExtract_reads_text_and_attr()
    {
        var html = "<ul><li><a href='/x'>Первый</a></li><li><a href='/y'>Второй</a></li></ul>";

        var byText = await new HtmlExtractBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["selector"] = "ul li a", ["targetField"] = "links",
        }, items: [new Item(new JsonObject { ["html"] = html })]),
            CancellationToken.None);
        var links = byText.Ports["main"].Single().Json["links"]!.AsArray();
        Assert.Equal(2, links.Count);
        Assert.Equal("Первый", (string?)links[0]!);

        var byAttr = await new HtmlExtractBlock().ExecuteAsync(TestBlocks.Ctx(new JsonObject
        {
            ["selector"] = "a", ["attr"] = "href", ["targetField"] = "hrefs",
        }, items: [new Item(new JsonObject { ["html"] = html })]), CancellationToken.None);
        var hrefs = byAttr.Ports["main"].Single().Json["hrefs"]!.AsArray();
        Assert.Equal("/x", (string?)hrefs[0]!);
        Assert.Equal("/y", (string?)hrefs[1]!);
    }

    [Fact]
    public async Task AppendToList_accumulates_across_calls()
    {
        var vars = new VariableScope();
        var config = new JsonObject { ["name"] = "collected", ["expr"] = "={{ $json.v }}" };

        foreach (var item in new[] { J("""{ "v": 1 }"""), J("""{ "v": 2 }""") })
        {
            await new AppendToListBlock().ExecuteAsync(
                TestBlocks.Ctx(config, items: [item], vars: vars), CancellationToken.None);
        }
        vars.TryGet("collected", out var list);
        Assert.Equal([1L, 2L], ((JsonArray)list!).Select(v => (long)v!).ToList());
    }

    [Fact]
    public async Task Counter_increments_and_steps_down()
    {
        var vars = new VariableScope();
        var up = new JsonObject { ["name"] = "hits" };
        await new CounterBlock().ExecuteAsync(TestBlocks.Ctx(up, vars: vars), CancellationToken.None);
        var second = await new CounterBlock().ExecuteAsync(
            TestBlocks.Ctx(up, vars: vars), CancellationToken.None);
        Assert.Equal(2, (long)second.Ports["main"].Single().Json["value"]!);

        var down = new JsonObject { ["name"] = "hits", ["delta"] = -5 };
        var stepped = await new CounterBlock().ExecuteAsync(
            TestBlocks.Ctx(down, vars: vars), CancellationToken.None);
        Assert.Equal(-3, (long)stepped.Ports["main"].Single().Json["value"]!);
    }
}
