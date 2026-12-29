using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>
/// S6 (аудит 2026-12-29): реальная JSON-Schema валидация конфига узла против схемы блока.
/// Раньше Gateway регистрировал <see cref="AlwaysValidValidator"/> — §12-5 Validation
/// был конвейерным no-op. Здесь — подмножество draft 2020-12, покрывающее все 202 схемы
/// Blocks.Std (type/properties/required/enum/minimum/maximum/pattern/items/minItems/
/// additionalProperties:false). Ключи представления (title/description/format/default)
/// семантики валидации не имеют и игнорируются. Рекурсивна по вложенным properties/items.
/// Схемы anyOf/oneOf/$ref/$defs в корпусе блоков не используются — встретив их,
/// узел считается валидным (fail-open по схеме, как и прежде).
/// </summary>
public sealed class BlockConfigSchemaValidator(BlockRegistry registry) : IBlockInputValidator
{
    public Task<ValidationOutcome> ValidateAsync(BlockContext ctx, CancellationToken ct)
    {
        var errors = new List<string>();
        BlockSchema? schema = null;
        try { schema = registry.Resolve(ctx.BlockType).Schema; }
        catch (KeyNotFoundException)
        {
            // незарегистрированный тип — Pipeline упадёт на Resolve блока с точной ошибкой
        }
        if (schema?.Json is { Count: > 0 } root)
            Validate("config", ctx.Config, root, errors);
        return Task.FromResult(new ValidationOutcome(errors.Count == 0, [.. errors]));
    }

    private static void Validate(string path, JsonNode? value, JsonObject schema, List<string> errors)
    {
        // unimplemented-ключи схемы: не строим выводы (fail-open), проверяем только знакомое
        var exotic = schema.ContainsKey("anyOf") || schema.ContainsKey("oneOf")
            || schema.ContainsKey("allOf") || schema.ContainsKey("$ref");
        if (exotic)
            return;

        var actual = TypeOf(value);
        if (SchemaTypes(schema) is { } expected && !expected.Any(e => TypeMatches(actual, e)))
            errors.Add($"{path}: ожидается {string.Join(" | ", expected)}, получено «{actual}»");

        switch (value)
        {
            case JsonObject obj:
                ValidateObject(path, obj, schema, errors);
                break;
            case JsonArray array:
                ValidateArray(path, array, schema, errors);
                break;
            case JsonValue scalar:
                ValidateScalar(path, scalar, schema, errors);
                break;
        }
    }

    private static void ValidateObject(string path, JsonObject obj, JsonObject schema, List<string> errors)
    {
        if (schema["properties"]?.AsObject() is { } props)
            foreach (var (name, subschema) in props)
                if (obj.ContainsKey(name) && subschema is JsonObject sub)
                    Validate($"{path}.{name}", obj[name], sub, errors);

        if (schema["required"]?.AsArray() is { } required)
            foreach (var name in required)
                if (name is JsonValue v && v.TryGetValue<string>(out var field)
                    && !obj.ContainsKey(field))
                    errors.Add($"{path}.{field}: обязательное поле отсутствует (required)");

        var forbidden = schema["additionalProperties"] is JsonValue ap && ap.TryGetValue<bool>(out var flag) && !flag;
        if (forbidden && schema["properties"]?.AsObject() is { } allowed)
            foreach (var (key, _) in obj)
                if (!allowed.ContainsKey(key))
                    errors.Add($"{path}.{key}: свойство не объявлено в схеме (additionalProperties: false)");
    }

    private static void ValidateArray(string path, JsonArray array, JsonObject schema, List<string> errors)
    {
        if (schema["items"] is JsonObject itemsSchema)
            for (var i = 0; i < array.Count; i++)
                Validate($"{path}[{i}]", array[i], itemsSchema, errors);

        if (schema["minItems"] is JsonValue minNode && minNode.TryGetValue<int>(out var minItems)
            && array.Count < minItems)
            errors.Add($"{path}: минимум {minItems} элемент(ов), получено {array.Count} (minItems)");
    }

    private static void ValidateScalar(string path, JsonValue scalar, JsonObject schema, List<string> errors)
    {
        if (schema["enum"]?.AsArray() is { } values)
        {
            var ok = false;
            foreach (var candidate in values)
                if (JsonNode.DeepEquals(scalar, candidate)) { ok = true; break; }
            if (!ok)
                errors.Add($"{path}: значение {scalar.ToJsonString()} вне допустимых (enum)");
        }

        if (scalar.TryGetValue<double>(out var number))
        {
            if (schema["minimum"] is JsonValue minNode && minNode.TryGetValue<double>(out var min) && number < min)
                errors.Add($"{path}: {number} меньше минимума {min} (minimum)");
            if (schema["maximum"] is JsonValue maxNode && maxNode.TryGetValue<double>(out var max) && number > max)
                errors.Add($"{path}: {number} больше максимума {max} (maximum)");
        }

        if (schema["pattern"] is JsonValue patNode && patNode.TryGetValue<string>(out var pattern)
            && scalar.TryGetValue<string>(out var text)
            && !Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant))
            errors.Add($"{path}: «{text}» не соответствует шаблону {pattern} (pattern)");
    }

    private static string TypeOf(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v when v.TryGetValue<bool>(out _) => "boolean",
        JsonValue v when v.TryGetValue<decimal>(out var d) && d == decimal.Truncate(d) => "integer",
        JsonValue v when v.TryGetValue<decimal>(out _) => "number",
        _ => "string",
    };

    /// <summary>JSON Schema: number принимает целые (integer — подтип number); null — отдельный тип.</summary>
    private static bool TypeMatches(string actual, string expected) =>
        expected == actual || (expected == "number" && actual == "integer");

    private static IReadOnlyList<string>? SchemaTypes(JsonObject schema)
    {
        var typeToken = schema["type"];
        if (typeToken is JsonValue t && t.TryGetValue<string>(out var single))
            return [single];
        if (typeToken is JsonArray many)
        {
            var list = new List<string>();
            foreach (var item in many)
                if (item is JsonValue v && v.TryGetValue<string>(out var s))
                    list.Add(s);
            return list.Count > 0 ? list : null;
        }
        return null;
    }
}
