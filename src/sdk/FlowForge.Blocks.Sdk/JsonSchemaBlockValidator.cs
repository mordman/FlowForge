using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FlowForge.Blocks;

/// <summary>
/// S6 (аудит 2026-12-29): JSON-Schema валидация входов/конфига блока (§12-5) — вместо
/// dev-заглушки AlwaysValidValidator. Схема берётся из реестра (BlockRegistry → IBlock.Schema).
/// Поддерживается подмножество JSON Schema, реально используемое схемами блоков платформы
/// (сплошной просмотр BlockSchemas всех групп): type (в т.ч. массив типов), properties, required,
/// additionalProperties, enum, minimum/maximum, minLength/maxLength, minItems/maxItems, items,
/// pattern; default/title/description/format — аннотации, на валидацию не влияют.
/// Режимы: enforce — расхождения дают ValidationOutcome.Valid=false (ValidationMiddleware
/// поднимет BlockValidationException до бизнес-логики блока); log (безопасный rollout) —
/// расхождения только в лог, запуск не блокируется. Выбор режима — на хосте (Gateway:
/// FlowForge:BlockInputValidation = off | log | enforce, дефолт log).
/// </summary>
public sealed class JsonSchemaBlockValidator(
    BlockRegistry registry,
    ILogger<JsonSchemaBlockValidator> logger,
    bool enforce = false) : IBlockInputValidator
{
    public Task<ValidationOutcome> ValidateAsync(BlockContext ctx, CancellationToken ct)
    {
        var errors = new List<string>();
        // Тип не из реестра — сохраняем AlwaysValid-семантику: исполнение упадёт на Resolve с явной ошибкой
        if (string.IsNullOrEmpty(ctx.BlockType) || !registry.Exists(ctx.BlockType))
            return Task.FromResult(new ValidationOutcome(true, errors));

        var schema = registry.Resolve(ctx.BlockType).Schema.Json;
        Validate(schema, ctx.Config, "$", errors);
        if (errors.Count == 0)
            return Task.FromResult(new ValidationOutcome(true, errors));
        if (enforce)
            return Task.FromResult(new ValidationOutcome(false, errors));

        // log-режим (дефолт): не блокируем запуск — фиксируем расхождение для наблюдения
        logger.LogWarning(
            "S6: конфиг блока {BlockType} (run {RunId}, узел {BlockId}) не соответствует JSON-Schema: {Errors}",
            ctx.BlockType, ctx.RunId, ctx.BlockId, string.Join("; ", errors));
        return Task.FromResult(new ValidationOutcome(true, errors));
    }

    /// <summary>Рекурсивная проверка instance против поддерживаемого подмножества JSON Schema.</summary>
    internal static void Validate(JsonObject schema, JsonNode? instance, string path, List<string> errors)
    {
        if (schema["type"] is { } typeNode && !TypeMatches(typeNode, instance))
        {
            errors.Add($"{path}: тип {Describe(instance)} не соответствует схеме {DescribeType(typeNode)}");
            return;   // при неверном типе дальнейшие проверки бессмысленны
        }

        if (instance is JsonObject obj)
        {
            if (schema["required"] is JsonArray required)
                foreach (var nameNode in required)
                    if (nameNode is JsonValue nameValue && nameValue.TryGetValue<string>(out var field)
                        && !obj.ContainsKey(field))
                        errors.Add($"{path}: отсутствует обязательное поле '{field}'");

            var props = schema["properties"] as JsonObject;
            if (props is not null)
                foreach (var (propName, sub) in props)
                    if (obj.TryGetPropertyValue(propName, out var value) && sub is JsonObject subSchema)
                        Validate(subSchema, value, $"{path}.{propName}", errors);

            if (schema["additionalProperties"] is JsonValue { } additional
                && additional.TryGetValue<bool>(out var allowAdditional) && !allowAdditional)
                foreach (var key in obj.Select(kv => kv.Key))
                    if (props?.ContainsKey(key) != true)
                        errors.Add($"{path}: поле '{key}' не объявлено в схеме (additionalProperties=false)");
        }

        if (instance is JsonArray arr)
        {
            if (schema["items"] is JsonObject itemSchema)
                for (var i = 0; i < arr.Count; i++)
                    Validate(itemSchema, arr[i], $"{path}[{i}]", errors);
            if (schema["minItems"] is JsonValue { } minItemsNode && minItemsNode.TryGetValue<int>(out var minItems)
                && arr.Count < minItems)
                errors.Add($"{path}: элементов {arr.Count} меньше minItems={minItems}");
            if (schema["maxItems"] is JsonValue { } maxItemsNode && maxItemsNode.TryGetValue<int>(out var maxItems)
                && arr.Count > maxItems)
                errors.Add($"{path}: элементов {arr.Count} больше maxItems={maxItems}");
        }

        if (instance is JsonValue value)
        {
            if (schema["enum"] is JsonArray allowed && allowed.Count > 0
                && !allowed.Any(e => JsonNode.DeepEquals(e, value)))
                errors.Add($"{path}: значение не входит в enum схемы");

            if (value.TryGetValue<double>(out var number))
            {
                if (schema["minimum"] is JsonValue { } minNode && minNode.TryGetValue<double>(out var min)
                    && number < min)
                    errors.Add($"{path}: {number} меньше minimum={min}");
                if (schema["maximum"] is JsonValue { } maxNode && maxNode.TryGetValue<double>(out var max)
                    && number > max)
                    errors.Add($"{path}: {number} больше maximum={max}");
            }

            if (value.TryGetValue<string>(out var text))
            {
                if (schema["minLength"] is JsonValue { } minLengthNode
                    && minLengthNode.TryGetValue<int>(out var minLength) && text.Length < minLength)
                    errors.Add($"{path}: длина {text.Length} меньше minLength={minLength}");
                if (schema["maxLength"] is JsonValue { } maxLengthNode
                    && maxLengthNode.TryGetValue<int>(out var maxLength) && text.Length > maxLength)
                    errors.Add($"{path}: длина {text.Length} больше maxLength={maxLength}");
                if (schema["pattern"] is JsonValue { } patternNode && patternNode.TryGetValue<string>(out var pattern))
                    try
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
                            errors.Add($"{path}: не соответствует pattern '{pattern}'");
                    }
                    catch (ArgumentException)
                    {
                        // некорректный regex в схеме — пропускаем проверку (аннотация, не блокер)
                    }
            }
        }
    }

    private static bool TypeMatches(JsonNode typeNode, JsonNode? instance) => typeNode switch
    {
        JsonArray types => types.Any(t =>
            t is JsonValue v && v.TryGetValue<string>(out var s) && SingleTypeMatches(s, instance)),
        JsonValue v => !v.TryGetValue<string>(out var name) || SingleTypeMatches(name, instance),
        _ => true,
    };

    private static bool SingleTypeMatches(string type, JsonNode? instance) => type switch
    {
        "object" => instance is JsonObject,
        "array" => instance is JsonArray,
        "string" => instance is JsonValue v && v.TryGetValue<string>(out _),
        "integer" => instance is JsonValue v && v.TryGetValue<double>(out var d)
            && double.IsFinite(d) && d == Math.Floor(d),
        "number" => instance is JsonValue v && v.TryGetValue<double>(out _),
        "boolean" => instance is JsonValue v && v.TryGetValue<bool>(out _),
        "null" => instance is null,
        _ => true,   // нестандартный тип в схеме — не блокируем (аннотация)
    };

    private static string Describe(JsonNode? instance) => instance switch
    {
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v when v.TryGetValue<string>(out _) => "string",
        JsonValue v when v.TryGetValue<bool>(out _) => "boolean",
        JsonValue v when v.TryGetValue<double>(out _) => "number",
        null => "null",
        _ => "value",
    };

    private static string DescribeType(JsonNode typeNode) => typeNode is JsonArray arr
        ? string.Join("|", arr.Select(t => t?.ToString() ?? ""))
        : typeNode.ToString();
}
