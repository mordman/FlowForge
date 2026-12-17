using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;
using System.Xml.Xsl;
using FlowForge.Expressions;
using HtmlAgilityPack;

namespace FlowForge.Blocks.Std;

/// <summary>ETL-05 ParseXml: разбор XML-строки + XPath (§4.3). Повторяющиеся
/// элементы → массивы, атрибуты → «@name», текст → «#text».</summary>
[Block("ETL.ParseXml", "1.0.0", Category = "ETL", DisplayName = "ParseXml (разбор XML)")]
public sealed class ParseXmlBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.ParseXml";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "xmlField": { "type": "string", "default": "xml", "title": "Поле item с XML" },
            "xml": { "type": "string", "title": "XML напрямую (выражение)" },
            "xpath": { "type": "string", "title": "XPath к узлам (иначе корень)" },
            "targetField": { "type": "string", "default": "parsed", "title": "Куда записать JSON" }
          }
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var xmlField = ctx.Config.Get<string>("xmlField") ?? "xml";
        var targetField = ctx.Config.Get<string>("targetField") ?? "parsed";
        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var source = ctx.Config.Get<string>("xml") is { Length: > 0 } template
                ? Engine.Interpolate(template, ectx)
                : item.Json[xmlField]?.ToString();
            if (string.IsNullOrWhiteSpace(source))
                throw new InvalidOperationException(
                    $"ETL.ParseXml: пустой XML (поле {xmlField} или config.xml)");
            var document = XDocument.Parse(source);
            IEnumerable<XObject> nodes = string.IsNullOrWhiteSpace(ctx.Config.Get<string>("xpath"))
                ? [document.Root ?? throw new InvalidOperationException("ETL.ParseXml: нет корневого элемента")]
                : document.XPathSelectElements(ctx.Config.Get<string>("xpath")!);

            var json = item.Json.DeepClone().AsObject();
            json[targetField] = nodes.Select(n => ToJson(n)).ToJsonArrayNode();
            items.Add(new Item(json));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    internal static JsonNode ToJson(XObject node) => node switch
    {
        XElement element => ElementToJson(element),
        XAttribute attr => JsonValue.Create(attr.Value)!,
        XText text => JsonValue.Create(text.Value)!,
        _ => JsonValue.Create(node.ToString())!,
    };

    private static JsonObject ElementToJson(XElement element)
    {
        var json = new JsonObject();
        foreach (var attribute in element.Attributes())
            json[$"@{attribute.Name}"] = attribute.Value;
        var children = element.Elements().GroupBy(e => e.Name.LocalName).ToList();
        if (children.Count == 0)
        {
            var text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
            if (text.Length > 0)
                json["#text"] = text;
            return json;
        }
        foreach (var group in children)
            json[group.Key] = group.Count() == 1
                ? ElementToJson(group.First())
                : group.Select(e => (JsonNode?)ElementToJson(e)).ToJsonArrayNode();
        return json;
    }
}

/// <summary>ETL-06 XsltTransform: XSLT-преобразование XML (§4.3).</summary>
[Block("ETL.XsltTransform", "1.0.0", Category = "ETL", DisplayName = "XsltTransform (XSLT)")]
public sealed class XsltTransformBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.XsltTransform";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "xmlField": { "type": "string", "default": "xml" },
            "xslt": { "type": "string", "title": "XSLT-шаблон" },
            "targetField": { "type": "string", "default": "transformed" }
          },
          "required": ["xslt"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var xslt = ctx.Config.Get<string>("xslt")
            ?? throw new InvalidOperationException("ETL.XsltTransform: config.xslt обязателен");
        var transform = new XslCompiledTransform();
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore };
        using (var reader = System.Xml.XmlReader.Create(new StringReader(xslt), settings))
            transform.Load(reader);
        var xmlField = ctx.Config.Get<string>("xmlField") ?? "xml";
        var targetField = ctx.Config.Get<string>("targetField") ?? "transformed";

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var source = item.Json[xmlField]?.ToString()
                ?? throw new InvalidOperationException($"ETL.XsltTransform: поле {xmlField} пусто");
            var writer = new StringWriter();
            transform.Transform(XDocument.Parse(source).CreateReader(), null, writer);
            var json = item.Json.DeepClone().AsObject();
            json[targetField] = writer.ToString();
            items.Add(new Item(json));
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}

/// <summary>ETL-09 SortRows: сортировка items по ключу-выражению (asc/desc),
/// стабильная; thenBy — дополнительные ключи.</summary>
[Block("ETL.SortRows", "1.0.0", Category = "ETL", DisplayName = "SortRows (сортировка)")]
public sealed class SortRowsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.SortRows";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "key": { "type": "string", "title": "Ключ-выражение (={{ ... }})" },
            "order": { "type": "string", "enum": ["asc", "desc"], "default": "asc" },
            "thenBy": { "type": "array", "items": { "type": "string" },
                        "title": "Дополнительные ключи-выражения" }
          },
          "required": ["key"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var key = ctx.Config.Get<string>("key")
            ?? throw new InvalidOperationException("ETL.SortRows: config.key обязателен");
        var descending = ctx.Config.Get<string>("order") == "desc";
        var thenBy = ctx.Config.Get<JsonArray?>("thenBy") ?? [];
        var rows = ctx.Input.Items
            .Select((item, index) => (item, ectx: ExpressionBridge.Context(ctx, item, index)))
            .ToList();
        if (rows.Count == 0)
            return Task.FromResult(new BlockResult(
                new Dictionary<string, List<Item>> { ["main"] = [] }));

        var numeric = Engine.EvaluateToNode(key, rows[0].ectx) is JsonValue v && v.TryNumber(out _);
        object KeyOf((Item item, ExpressionContext ectx) row, string expr)
        {
            var node = Engine.EvaluateToNode(expr, row.ectx);
            return numeric && node is JsonValue jv && jv.TryNumber(out var d)
                ? (object)d
                : (object)(node?.ToString() ?? "");
        }

        IOrderedEnumerable<(Item item, ExpressionContext ectx)> ordered = descending
            ? rows.OrderByDescending(r => KeyOf(r, key))
            : rows.OrderBy(r => KeyOf(r, key));
        foreach (var next in thenBy.Select(n => n?.ToString() ?? "").Where(n => n.Length > 0))
            ordered = ordered.ThenBy(r => KeyOf(r, next));

        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [.. ordered.Select(x => x.item)],
        }));
    }

}

/// <summary>ETL-10 Aggregate: group by по ключам + меры sum/avg/min/max/count (§4.3).</summary>
[Block("ETL.Aggregate", "1.0.0", Category = "ETL", DisplayName = "Aggregate (группировка)")]
public sealed class AggregateBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.Aggregate";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "groupBy": { "type": "array", "items": { "type": "string" },
                         "title": "Ключи-выражения (={{ ... }})" },
            "measures": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string" },
                  "op": { "type": "string", "enum": ["sum", "avg", "min", "max", "count"] },
                  "expr": { "type": "string", "title": "Выражение значения (кроме count)" }
                },
                "required": ["name", "op"]
              }
            }
          },
          "required": ["groupBy"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var groupBy = (ctx.Config.Get<JsonArray?>("groupBy") ?? [])
            .Select(g => g?.ToString() ?? "").ToList();
        var measures = ctx.Config.Get<JsonArray?>("measures") ?? [];
        var groups = new Dictionary<string, (JsonObject keys, List<ExpressionContext> rows)>();

        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items[i], i);
            var keys = new JsonObject();
            foreach (var keyExpr in groupBy)
                keys[KeyName(keyExpr)] = Engine.EvaluateToNode(keyExpr, ectx)?.DeepClone();
            var signature = keys.ToJsonString();
            if (!groups.TryGetValue(signature, out var group))
                groups[signature] = (keys, [ectx]);
            else
                group.rows.Add(ectx);
        }

        var items = groups.Values.Select(g =>
        {
            var json = g.keys.DeepClone().AsObject();
            foreach (var measure in measures)
            {
                var m = measure!.AsObject();
                var name = (string?)m["name"] ?? "measure";
                var op = (string?)m["op"] ?? "count";
                ct.ThrowIfCancellationRequested();
                if (op == "count")
                {
                    json[name] = g.rows.Count;
                    continue;
                }
                var expr = (string?)m["expr"]
                    ?? throw new InvalidOperationException($"ETL.Aggregate: мера {name} ({op}) требует expr");
                var values = g.rows
                    .Select(r => Engine.EvaluateToNode(expr, r) is JsonValue v &&
                                 v.TryNumber(out var d) ? (double?)d : null)
                    .Where(v => v.HasValue)
                    .Select(v => v!.Value)
                    .ToList();
                if (values.Count == 0)
                {
                    json[name] = null;
                    continue;
                }
                json[name] = op switch
                {
                    "sum" => values.Sum(),
                    "avg" => Math.Round(values.Sum() / values.Count, 4),
                    "min" => values.Min(),
                    "max" => values.Max(),
                    _ => throw new InvalidOperationException($"ETL.Aggregate: неизвестная операция {op}"),
                };
            }
            return new Item(json);
        }).ToList();

        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }

    /// <summary>Имя ключа из выражения: "={{ $json.region }}" → "region" (прочее — как есть).</summary>
    private static string KeyName(string expr)
    {
        var inner = expr.Trim();
        var start = inner.IndexOf("{{");
        if (start >= 0)
        {
            var end = inner.LastIndexOf("}}");
            inner = inner[(start + 2)..(end > start ? end : inner.Length)].Trim();
        }
        else if (inner.StartsWith('='))
            inner = inner[1..].Trim();
        if (inner.StartsWith("$json."))
            inner = inner["$json.".Length..];
        return inner.Length > 0 ? inner : "key";
    }
}

/// <summary>ETL-11 JoinDatasets: inner/left/lookup соединение input items
/// с набором из выражения rightExpr (обычно $('Узел') / переменная) (§4.3).</summary>
[Block("ETL.JoinDatasets", "1.0.0", Category = "ETL", DisplayName = "JoinDatasets (соединение)")]
public sealed class JoinDatasetsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.JoinDatasets";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "mode": { "type": "string", "enum": ["inner", "left", "lookup"], "default": "inner" },
            "leftKey": { "type": "string", "title": "Ключ левого набора (выражение)" },
            "rightExpr": { "type": "string", "title": "Правый набор: выражение → массив ({{ $vars.right }})" },
            "rightKey": { "type": "string", "title": "Ключ правого набора (выражение)" },
            "rightPrefix": { "type": "string", "title": "Префикс полей правого набора" }
          },
          "required": ["leftKey", "rightExpr", "rightKey"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var mode = ctx.Config.Get<string>("mode") ?? "inner";
        var rightExpr = ctx.Config.Get<string>("rightExpr")
            ?? throw new InvalidOperationException("ETL.JoinDatasets: config.rightExpr обязателен");
        var leftKey = ctx.Config.Get<string>("leftKey")
            ?? throw new InvalidOperationException("ETL.JoinDatasets: config.leftKey обязателен");
        var rightKey = ctx.Config.Get<string>("rightKey")
            ?? throw new InvalidOperationException("ETL.JoinDatasets: config.rightKey обязателен");
        var rightPrefix = ctx.Config.Get<string>("rightPrefix");

        var baseCtx = ExpressionBridge.Context(ctx);
        var rightNode = Engine.EvaluateToNode(rightExpr, baseCtx)
            ?? throw new InvalidOperationException(
                "ETL.JoinDatasets: rightExpr не вернул массив (нужно ['…', …] / $('Узел'))");
        var right = (rightNode as JsonArray ?? new JsonArray { rightNode.DeepClone() })
            .Where(r => r is JsonObject)
            .Select(r => r!.AsObject())
            .GroupBy(r => Engine.EvaluateToNode(rightKey, RightContext(ctx, r))?.ToJsonString() ?? "null")
            .ToDictionary(g => g.Key, g => g.ToList());

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var key = Engine.EvaluateToNode(leftKey, ectx)?.ToJsonString() ?? "null";
            var matched = right.GetValueOrDefault(key);
            if (matched is { Count: > 0 })
            {
                foreach (var found in matched)
                {
                    var merged = item.Json.DeepClone().AsObject();
                    foreach (var (field, value) in found)
                        merged[rightPrefix is { Length: > 0 } ? $"{rightPrefix}{field}" : field] =
                            value?.DeepClone();
                    items.Add(new Item(merged));
                }
            }
            else if (mode != "inner")
            {
                items.Add(new Item(item.Json.DeepClone().AsObject()));
            }
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));

        static ExpressionContext RightContext(BlockContext ctx, JsonObject row) => new()
        {
            Json = row,
            ItemIndex = 0,
            Items = [],
            NodeOutputs = ctx.EffectiveNodeOutputs,
            Params = ctx.EffectiveParams,
            Vars = ctx.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
            Now = DateTimeOffset.UtcNow,
        };
    }
}

/// <summary>ETL-12 UnionDatasets: объединение input items с набором из otherExpr;
/// опциональная дедупликация по JSON-строке item (§4.3).</summary>
[Block("ETL.UnionDatasets", "1.0.0", Category = "ETL", DisplayName = "UnionDatasets (объединение)")]
public sealed class UnionDatasetsBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.UnionDatasets";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "otherExpr": { "type": "string", "title": "Второй набор: выражение → массив" },
            "dedupe": { "type": "boolean", "default": false, "title": "Убрать дубликаты" }
          },
          "required": ["otherExpr"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var otherExpr = ctx.Config.Get<string>("otherExpr")
            ?? throw new InvalidOperationException("ETL.UnionDatasets: config.otherExpr обязателен");
        var dedupe = ctx.Config.Get<bool?>("dedupe") ?? false;

        var other = Engine.EvaluateToNode(otherExpr, ExpressionBridge.Context(ctx));
        var union = new List<Item>(ctx.Input.Items);
        if (other is JsonArray array)
            foreach (var element in array.Where(e => e is JsonObject))
                union.Add(new Item(element!.AsObject().DeepClone().AsObject()));

        if (dedupe)
            union = union
                .GroupBy(i => i.Json.ToJsonString(), StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList();
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = union }));
    }
}

/// <summary>ETL-13 ConditionalSplit: разбиение потока по правилам (порядок важен,
/// первый match); без match — порт по умолчанию (defaultPort, иначе main) (§4.3).</summary>
[Block("ETL.ConditionalSplit", "1.0.0", Category = "ETL", DisplayName = "ConditionalSplit (ветвление потока)")]
public sealed class ConditionalSplitBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.ConditionalSplit";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "rules": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "port": { "type": "string" },
                  "condition": { "type": "string", "title": "Условие-выражение" }
                },
                "required": ["port", "condition"]
              }
            },
            "defaultPort": { "type": "string", "default": "main", "title": "Порт для остальных" }
          },
          "required": ["rules"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var rules = (ctx.Config.Get<JsonArray?>("rules") ?? []).Select(r => r!.AsObject()).ToList();
        if (rules.Count == 0)
            throw new InvalidOperationException("ETL.ConditionalSplit: config.rules пуст");
        var defaultPort = ctx.Config.Get<string>("defaultPort") ?? "main";

        var ports = new Dictionary<string, List<Item>>();
        for (var i = 0; i < ctx.Input.Items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = ctx.Input.Items[i];
            var ectx = ExpressionBridge.Context(ctx, item, i);
            var port = rules.FirstOrDefault(r =>
                Engine.IsTrue((string?)r["condition"] ?? "true", ectx))?["port"]?.ToString()
                ?? defaultPort;
            if (!ports.TryGetValue(port, out var bucket))
                ports[port] = bucket = [];
            bucket.Add(item);
        }
        return Task.FromResult(new BlockResult(ports));
    }
}

/// <summary>ETL-14 ValidateSchema: валидация items по мини-JSON Schema
/// (type/required/properties/items/enum/minLength/maxLength/minimum/maximum/pattern)
/// — честное подмножество draft 2020-12; полная схема — редактор/CI (§4.3).</summary>
[Block("ETL.ValidateSchema", "1.0.0", Category = "ETL", DisplayName = "ValidateSchema (валидация)")]
public sealed class ValidateSchemaBlock : IBlock
{
    public string TypeId => "ETL.ValidateSchema";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "targetField": { "type": "string", "title": "Валидируемое поле item (пусто — весь item)" },
            "schema": { "type": "object", "title": "Мини-JSON Schema" },
            "errorField": { "type": "string", "default": "schemaErrors" }
          },
          "required": ["schema"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var schema = ctx.Config.Get<JsonObject?>("schema")
            ?? throw new InvalidOperationException("ETL.ValidateSchema: config.schema обязателен");
        var targetField = ctx.Config.Get<string>("targetField");
        var errorField = ctx.Config.Get<string>("errorField") ?? "schemaErrors";

        var valid = new List<Item>();
        var invalid = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var target = targetField is { Length: > 0 } ? item.Json[targetField] : item.Json;
            var errors = new JsonArray();
            Validate("item", target, schema, errors);
            var enriched = item.Json.DeepClone().AsObject();
            if (errors.Count == 0)
                valid.Add(new Item(enriched));
            else
            {
                enriched[errorField] = errors;
                invalid.Add(new Item(enriched));
            }
        }
        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["valid"] = valid,
            ["invalid"] = invalid,
        }));
    }

    private static void Validate(string path, JsonNode? value, JsonObject schema, JsonArray errors)
    {
        if (schema["type"] is JsonValue typeValue)
        {
            var expected = typeValue.ToString();
            var actual = value switch
            {
                null => "null",
                JsonObject => "object",
                JsonArray => "array",
                JsonValue v when v.TryGetValue<bool>(out _) => "boolean",
                JsonValue v when v.TryGetValue<decimal>(out _) => "number",
                JsonValue v when v.TryGetValue<string>(out _) => "string",
                _ => "unknown",
            };
            var ok = expected switch
            {
                "integer" => value is JsonValue v && v.TryGetValue<decimal>(out var d) && d == Math.Truncate(d),
                _ => actual == expected,
            };
            if (!ok)
                errors.Add($"{path}: ожидается {expected}, получено {actual}");
        }

        if (value is JsonValue enumValue && schema["enum"] is JsonArray allowed &&
            !allowed.Any(a => a?.ToJsonString() == value.ToJsonString()))
            errors.Add($"{path}: вне enum ({enumValue})");

        if (value is JsonValue number && number.TryNumber(out var num))
        {
            if (schema["minimum"] is JsonValue min && min.TryNumber(out var minimum) && num < minimum)
                errors.Add($"{path}: {num} < minimum {minimum}");
            if (schema["maximum"] is JsonValue max && max.TryNumber(out var maximum) && num > maximum)
                errors.Add($"{path}: {num} > maximum {maximum}");
        }

        if (value is JsonValue text && text.TryGetValue<string>(out var str))
        {
            if (schema["minLength"] is JsonValue minL && minL.TryGetValue<int>(out var minLength) &&
                str.Length < minLength)
                errors.Add($"{path}: длина {str.Length} < minLength {minLength}");
            if (schema["maxLength"] is JsonValue maxL && maxL.TryGetValue<int>(out var maxLength) &&
                str.Length > maxLength)
                errors.Add($"{path}: длина {str.Length} > maxLength {maxLength}");
            if (schema["pattern"] is JsonValue pattern &&
                !Regex.IsMatch(str, pattern.ToString()))
                errors.Add($"{path}: не соответствует pattern {pattern}");
        }

        if (value is JsonObject obj)
        {
            if (schema["required"] is JsonArray required)
                foreach (var field in required)
                {
                    var name = field?.ToString();
                    if (name is not null && !obj.ContainsKey(name))
                        errors.Add($"{path}: нет обязательного поля {name}");
                }
            if (schema["properties"] is JsonObject properties)
                foreach (var (field, fieldSchema) in properties)
                    if (obj.ContainsKey(field))
                        Validate($"{path}.{field}", obj[field], fieldSchema!.AsObject(), errors);
        }

        if (value is JsonArray array && schema["items"] is JsonObject itemSchema)
            for (var i = 0; i < array.Count; i++)
                Validate($"{path}[{i}]", array[i], itemSchema, errors);
    }
}

/// <summary>ETL-18 HtmlExtract: извлечение данных из HTML по CSS-селектору
/// (HtmlAgilityPack): текст узла или атрибут (§4.3).</summary>
[Block("ETL.HtmlExtract", "1.0.0", Category = "ETL", DisplayName = "HtmlExtract (CSS-извлечение)")]
public sealed class HtmlExtractBlock : IBlock
{
    private static readonly ExpressionEngine Engine = new();
    public string TypeId => "ETL.HtmlExtract";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "htmlField": { "type": "string", "default": "html", "title": "Поле item с HTML" },
            "html": { "type": "string", "title": "HTML напрямую (выражение)" },
            "selector": { "type": "string", "title": "CSS-селектор (ul li a, .price, #x, a[href]) или XPath" },
            "attr": { "type": "string", "title": "Атрибут вместо текста (например href)" },
            "targetField": { "type": "string", "default": "extracted", "title": "Куда записать" },
            "asItems": { "type": "boolean", "default": false, "title": "Каждое совпадение — новый item" }
          },
          "required": ["selector"]
        }
        """));

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var selector = ctx.Config.Get<string>("selector")
            ?? throw new InvalidOperationException("ETL.HtmlExtract: config.selector обязателен");
        var htmlField = ctx.Config.Get<string>("htmlField") ?? "html";
        var targetField = ctx.Config.Get<string>("targetField") ?? "extracted";
        var attr = ctx.Config.Get<string>("attr");
        var asItems = ctx.Config.Get<bool?>("asItems") ?? false;

        var items = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ectx = ExpressionBridge.Context(ctx, item);
            var source = ctx.Config.Get<string>("html") is { Length: > 0 } template
                ? Engine.Interpolate(template, ectx)
                : item.Json[htmlField]?.ToString();
            if (string.IsNullOrWhiteSpace(source))
                throw new InvalidOperationException($"ETL.HtmlExtract: пустой HTML ({htmlField})");
            var document = new HtmlDocument();
            document.LoadHtml(source);
            var xpath = CssXPath.ToXPath(selector);
            var picked = document.DocumentNode.SelectNodes(xpath) as IEnumerable<HtmlNode> ?? [];
            var values = picked.Select(n => attr is { Length: > 0 } ? n.GetAttributeValue(attr, "") : n.InnerText.Trim())
                .Where(v => v.Length > 0).ToList();
            if (asItems)
                items.AddRange(values.Select(v => new Item(new JsonObject { [targetField] = v })));
            else
            {
                var json = item.Json.DeepClone().AsObject();
                json[targetField] = new JsonArray([.. values.Select(v => (JsonNode?)v)]);
                items.Add(new Item(json));
            }
        }
        return Task.FromResult(new BlockResult(
            new Dictionary<string, List<Item>> { ["main"] = items }));
    }
}

internal static class CssXPath
{
    /// <summary>Базовые CSS-селекторы → XPath: 'ul li a', '.price', '#x',
    /// 'a.link', 'a[href]'; содержит '/', '@', '[' в начале — уже XPath.</summary>
    public static string ToXPath(string css)
    {
        var trimmed = css.Trim();
        if (trimmed.StartsWith('/') || trimmed.StartsWith('(') ||
            trimmed.StartsWith("@") || trimmed.Contains('/'))
            return trimmed;

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var steps = new List<string>();
        foreach (var part in parts)
        {
            var segments = part.Split('.');
            var bracket = segments[0].IndexOf('[');
            var attribute = "";
            var tag = segments[0];
            if (bracket >= 0)
            {
                attribute = segments[0][(bracket + 1)..].TrimEnd(']');
                tag = segments[0][..bracket];
            }
            var step = tag.Length == 0 ? "*" : tag;
            if (attribute.Length > 0 && !attribute.Contains(' ') && !step.StartsWith("*[@id="))
                step += $"[@{attribute}]";
            for (var i = 1; i < segments.Length; i++)
                step += $"[contains(concat(' ', normalize-space(@class), ' '), ' {segments[i]} ')]";
            if (step.StartsWith("#", StringComparison.Ordinal))
                step = $"*[@id='{step[1..]}']";
            steps.Add(step);
        }
        return ".//" + string.Join("/", steps);
    }
}

internal static class JsonArrayExtensions
{
    public static JsonArray ToJsonArrayNode(this IEnumerable<JsonNode?> nodes) => [.. nodes];
    public static JsonArray ToJsonArrayNode(this IEnumerable<JsonObject> objects)
        => [.. objects.Select(o => (JsonNode?)o)];

    /// <summary>Число из JsonValue: системная таблица конверсий JsonValue строга
    /// (long→decimal не читается), поэтому явные long/double ветки.</summary>
    public static bool TryNumber(this JsonValue value, out double number)
    {
        if (value.TryGetValue<double>(out number)) return true;
        if (value.TryGetValue<long>(out var l))
        {
            number = l;
            return true;
        }
        return false;
    }
}
