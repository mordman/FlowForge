using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Jint;

namespace FlowForge.Expressions;

/// <summary>
/// Движок выражений на Jint (ADR-0003): интерполяция {{ expr }} и полное поле-выражение
/// ={{ expr }} (§2). Каждый вызов — новый Engine: лимиты CPU/память/утверждения действуют
/// на один вызов (per-call reset), глобальные переменные не протекают между вызовами.
/// Кэш компиляции — PrepareScript — вводится в M1.3 (нагрузочная оптимизация).
/// </summary>
public sealed class ExpressionEngine
{
    private static readonly Regex InterpolationPattern = new(@"\{\{(.*?)\}\}", RegexOptions.Compiled);
    private static readonly Regex FullFieldPattern = new(@"^=\{\{([\s\S]*)\}\}$", RegexOptions.Compiled);
    private readonly ExpressionOptions _options;

    public ExpressionEngine(ExpressionOptions? options = null)
        => _options = options ?? ExpressionOptions.Default;

    /// <summary>Вычислить значение поля: "={{ expr }}" → типизированный результат, иначе — исходная строка.</summary>
    public object? Evaluate(string expression, ExpressionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var match = FullFieldPattern.Match(expression.Trim());
        return match.Success ? EvaluateInner(match.Groups[1].Value, ctx) : expression;
    }

    /// <summary>Интерполяция {{ expr }} внутри строки; строка "={{ ... }}" целиком → типизированное значение, приведённое к строке.</summary>
    public string Interpolate(string text, ExpressionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(text);
        var full = FullFieldPattern.Match(text.Trim());
        if (full.Success)
            return ToDisplayString(EvaluateInner(full.Groups[1].Value, ctx));

        var count = 0;
        return InterpolationPattern.Replace(text, m =>
        {
            count++;
            if (count > _options.MaxInterpolations)
                throw new ExpressionException(
                    $"{ExpressionException.ErrorCode}: слишком много интерполяций (> {_options.MaxInterpolations})");
            return ToDisplayString(EvaluateInner(m.Groups[1].Value, ctx));
        });
    }

    /// <summary>Значение конфигурации блока как JsonNode: полное поле-выражение → тип, иначе интерполированная строка.</summary>
    public JsonNode? EvaluateToNode(string raw, ExpressionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var trimmed = raw.Trim();
        var full = FullFieldPattern.Match(trimmed);
        if (!full.Success)
            return JsonValue.Create(Interpolate(raw, ctx));

        return ToJsonNode(EvaluateInner(full.Groups[1].Value, ctx));
    }

    /// <summary>Истинность выражения по JS-семантике (truthiness) — FilterRows/IfElse (§1.4).</summary>
    public bool IsTrue(string conditionExpression, ExpressionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(conditionExpression);
        var inner = FullFieldPattern.Match(conditionExpression.Trim()) is { Success: true } m
            ? m.Groups[1].Value
            : conditionExpression;
        using var engine = CreateEngine(ctx);
        try
        {
            engine.Execute(BuildPrelude(ctx, strict: true));
            engine.Execute($"var __ffResult = ({inner});");
            return engine.Evaluate("__ffTruthy(__ffResult)").AsBoolean();
        }
        catch (Exception ex) when (ex is not ExpressionException)
        {
            throw Wrap(ex);
        }
    }

    /// <summary>Сырой JS (SCR.JavaScript, §4.4): код мутирует $json; вернуть $json после исполнения.</summary>
    public JsonObject? ScriptJson(string code, ExpressionContext ctx)
    {
        var engine = RunScript(code, ctx);
        try
        {
            var json = engine.Evaluate("JSON.stringify($json)").AsString();
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (Exception ex) when (ex is not ExpressionException)
        {
            throw Wrap(ex);
        }
        finally
        {
            engine.Dispose();
        }
    }

    /// <summary>Сырой JS (SCR.JavaScript, mode=allItems): код обязан задать глобальную переменную result (массив).</summary>
    public JsonArray ScriptResultArray(string code, ExpressionContext ctx)
    {
        var engine = RunScript(code, ctx);
        try
        {
            engine.Execute("var __ffArr = (typeof result === 'undefined' || result === null) ? [] : result;");
            var json = engine.Evaluate("JSON.stringify(__ffArr)").AsString();
            return JsonNode.Parse(json) as JsonArray
                ?? throw new ExpressionException($"{ExpressionException.ErrorCode}: result должен быть массивом");
        }
        catch (Exception ex) when (ex is not ExpressionException)
        {
            throw Wrap(ex);
        }
        finally
        {
            engine.Dispose();
        }
    }

    private Engine RunScript(string code, ExpressionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(code);
        var engine = CreateEngine(ctx);
        try
        {
            engine.Execute(BuildPrelude(ctx, strict: false));
            engine.Execute(code);
            return engine;
        }
        catch (Exception ex)
        {
            engine.Dispose();
            throw Wrap(ex);
        }
    }

    private object? EvaluateInner(string expression, ExpressionContext ctx)
    {
        using var engine = CreateEngine(ctx);
        try
        {
            engine.Execute(BuildPrelude(ctx, strict: true));
            engine.Execute($"var __ffResult = ({expression});");
            if (engine.Evaluate("__ffResult === null").AsBoolean()) return null;
            if (engine.Evaluate("__ffResult === undefined").AsBoolean()) return null;
            var type = engine.Evaluate("typeof __ffResult").AsString();
            return type switch
            {
                "string" => CheckedString(engine),
                "boolean" => engine.Evaluate("__ffResult").AsBoolean(),
                "number" => ToClrNumber(engine.Evaluate("__ffResult").AsNumber()),
                "object" => StringifyResult(engine),
                _ => throw new ExpressionException(
                    $"{ExpressionException.ErrorCode}: недопустимый тип результата выражения: {type}"),
            };
        }
        catch (Exception ex) when (ex is not ExpressionException)
        {
            throw Wrap(ex);
        }
    }

    private string CheckedString(Engine engine)
    {
        var value = engine.Evaluate("__ffResult").AsString();
        if (value.Length > _options.MaxResultBytes)
            throw new ExpressionException(
                $"{ExpressionException.ErrorCode}: результат превышает {_options.MaxResultBytes} байт");
        return value;
    }

    private JsonNode? StringifyResult(Engine engine)
    {
        var json = engine.Evaluate("JSON.stringify(__ffResult)").AsString();
        if (json.Length > _options.MaxResultBytes)
            throw new ExpressionException(
                $"{ExpressionException.ErrorCode}: результат превышает {_options.MaxResultBytes} байт");
        return JsonNode.Parse(json);
    }

    private Engine CreateEngine(ExpressionContext ctx)
    {
        var engine = new Engine(o =>
        {
            o.TimeoutInterval(TimeSpan.FromMilliseconds(_options.CpuTimeoutMs));
            o.MaxStatements(_options.MaxStatements);
            o.LimitMemory(_options.MemoryLimitBytes);
            o.LimitRecursion(_options.MaxRecursionDepth);
        });
        engine.SetValue("__base64", new Func<string, string>(Base64Encode));
        engine.SetValue("__base64Decode", new Func<string, string>(Base64Decode));
        engine.SetValue("__sha256", new Func<string, string>(Sha256Hex));
        engine.SetValue("__sha512", new Func<string, string>(Sha512Hex));
        engine.SetValue("__secretRef", new Func<string, string>(name => SecretRef(ctx, name)));
        return engine;
    }

    private static string BuildPrelude(ExpressionContext ctx, bool strict)
    {
        var sb = new StringBuilder();
        if (strict) sb.AppendLine("\"use strict\";");
        sb.AppendLine("var $json = " + Js(ctx.Json) + ";");
        sb.AppendLine("var $vars = " + Js(ToJsonObject(ctx.Vars)) + ";");
        sb.AppendLine("var $params = " + Js(ToJsonObject(ctx.Params)) + ";");
        sb.AppendLine("var $env = " + Js(ToJsonObject(ctx.Env)) + ";");
        sb.AppendLine("var $items = " + Js(ItemsJson(ctx)) + ";");
        sb.AppendLine("var $nodes = " + Js(NodesJson(ctx)) + ";");
        sb.AppendLine("var $trigger = " + Js(ctx.Trigger) + ";");
        sb.AppendLine("var $item = { index: " + ctx.ItemIndex.ToString(CultureInfo.InvariantCulture)
            + ", itemId: " + JsLiteral(ctx.ItemId) + ", json: $json };");
        sb.AppendLine("var $node = { id: " + JsLiteral(ctx.NodeId) + ", name: " + JsLiteral(ctx.NodeName) + " };");
        sb.AppendLine("var $execution = { id: " + JsLiteral(ctx.RunId) + ", runIndex: "
            + ctx.RunIndex.ToString(CultureInfo.InvariantCulture) + " };");
        sb.AppendLine("var $workflow = { id: " + JsLiteral(ctx.WorkflowId) + ", name: "
            + JsLiteral(ctx.WorkflowName) + " };");
        sb.AppendLine("var $now = new Date("
            + ctx.Now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ");");
        sb.AppendLine("var $today = new Date($now.getFullYear(), $now.getMonth(), $now.getDate());");
        sb.AppendLine("""
            function $(name) {
                if (!Object.prototype.hasOwnProperty.call($nodes, name)) {
                    throw new Error("EXPR_ERROR: неизвестный узел '" + name + "'");
                }
                var o = $nodes[name];
                var w = { item: o.item || o, items: o.items || [o.item || o] };
                w.all = function () { return w.items; };
                w.first = function () { return w.items[0]; };
                w.last = function () { return w.items[w.items.length - 1]; };
                for (var k in o) {
                    if (Object.prototype.hasOwnProperty.call(o, k) && k !== "item" && k !== "items") w[k] = o[k];
                }
                return w;
            }
            function __ffTruthy(v) { return !!v; }
            function base64(s) { return __base64(String(s)); }
            function base64Decode(s) { return __base64Decode(String(s)); }
            function sha256(s) { return __sha256(String(s)); }
            function sha512(s) { return __sha512(String(s)); }
            function __pad(n, l) { var s = String(n); while (s.length < l) s = "0" + s; return s; }
            function formatDate(d, fmt) {
                return String(fmt)
                    .replace(/yyyy/g, String(d.getFullYear()))
                    .replace(/MM/g, __pad(d.getMonth() + 1, 2))
                    .replace(/dd/g, __pad(d.getDate(), 2))
                    .replace(/HH/g, __pad(d.getHours(), 2))
                    .replace(/mm/g, __pad(d.getMinutes(), 2))
                    .replace(/ss/g, __pad(d.getSeconds(), 2));
            }
            var $secrets = { ref: function (name) { return __secretRef(String(name)); } };
            """);
        return sb.ToString();
    }

    private static ExpressionException Wrap(Exception ex)
    {
        var message = ex.Message.Split('\n')[0].Trim();
        if (message.Length > 200) message = message[..200];
        return message.StartsWith(ExpressionException.ErrorCode, StringComparison.Ordinal)
            ? new ExpressionException(message)
            : new ExpressionException($"{ExpressionException.ErrorCode}: {message}");
    }

    private static string SecretRef(ExpressionContext ctx, string name)
    {
        if (ctx.Preview) return "[REDACTED]";
        if (ctx.SecretResolver is null)
            throw new ExpressionException(
                $"{ExpressionException.ErrorCode}: $secrets.ref('{name}') — резолвер секретов не настроен");
        return ctx.SecretResolver(name);
    }

    private static JsonObject? ToJsonObject<TValue>(IReadOnlyDictionary<string, TValue> values)
    {
        if (values.Count == 0) return [];
        var obj = new JsonObject();
        foreach (var (key, value) in values)
            obj[key] = value is null ? null : JsonSerializer.SerializeToNode(value);
        return obj;
    }

    private static JsonArray ItemsJson(ExpressionContext ctx)
    {
        var arr = new JsonArray();
        foreach (var item in ctx.Items)
            arr.Add(JsonNode.Parse(item.ToJsonString()));
        return arr;
    }

    private static JsonObject NodesJson(ExpressionContext ctx)
    {
        var obj = new JsonObject();
        foreach (var (name, output) in ctx.NodeOutputs)
            obj[name] = JsonNode.Parse(output.ToJsonString());
        return obj;
    }

    private static string Js(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static string JsLiteral(string? value) => value is null ? "null" : JsonSerializer.Serialize(value);

    private static object ToClrNumber(double d)
    {
        if (double.IsFinite(d) && Math.Abs(d) < 9_007_199_254_740_992.0 && Math.Floor(d) == d)
            return (long)d;
        return d;
    }

    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
    };

    private static string ToDisplayString(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        string s => s,
        JsonNode node => node.ToJsonString(),
        _ => value.ToString() ?? string.Empty,
    };

    private static string Base64Encode(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private static string Base64Decode(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static string Sha512Hex(string s) =>
        Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
