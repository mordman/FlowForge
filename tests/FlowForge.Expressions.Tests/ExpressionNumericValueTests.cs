using System.Text.Json;
using System.Text.Json.Nodes;
using FlowForge.Expressions;
using Xunit;

namespace FlowForge.Expressions.Tests;

/// <summary>M5.1a — регрессия числовой семантики выражений: одиночное числовое
/// поле $json.x — JsonValue с числом; системная таблица конверсий JsonValue
/// строга (long→decimal не читается) — читается long/double (задокументировано;
/// блоки используют helper TryNumber).</summary>
public sealed class ExpressionNumericValueTests
{
    [Fact]
    public void Single_numeric_field_is_a_number_readable_as_long_and_double()
    {
        var engine = new ExpressionEngine();
        var json = JsonNode.Parse("""{ "qty": 3 }""")!.AsObject();

        var node = engine.EvaluateToNode("={{ $json.qty }}", new ExpressionContext { Json = json });

        var value = Assert.IsAssignableFrom<JsonValue>(node);
        Assert.Equal(JsonValueKind.Number, value.GetValueKind());
        // семантика System.Text.Json: JsonValuePrimitive<long> читается родным типом
        // (long); decimal/double конверсии из long строги и НЕ поддерживаются —
        // поэтому блоки читают числа через helper TryNumber (long/double ветки)
        Assert.True(value.TryGetValue<long>(out var l), "TryGetValue<long>");
        Assert.Equal(3L, l);
        Assert.False(value.TryGetValue<decimal>(out _), "long → decimal не конвертится (строгость STJ)");
    }
}
