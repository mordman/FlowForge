using System.Data;
using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Expressions;

namespace FlowForge.Blocks.Std;

/// <summary>Общее для DB-блоков (§4.14): креды только через CredentialHub, параметризация обязательна.</summary>
internal static class DbBlockSupport
{
    public static (string Provider, string CredentialRef) ResolveConnection(BlockContext ctx, string blockName)
    {
        var provider = ctx.Config.Get<string>("provider")
            ?? throw new InvalidOperationException($"{blockName}: config.provider обязателен");
        var credentialRef = ctx.Config.Get<string>("credential")
            ?? throw new InvalidOperationException($"{blockName}: config.credential обязателен (§4.14: строка подключения — только через CredentialHub)");
        return (provider, credentialRef);
    }

    public static async Task<DbConnection> OpenConnectionAsync(
        BlockContext ctx, string blockName, string provider, string credentialRef, CancellationToken ct)
    {
        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var connectionString = credential["connectionString"]
            ?? throw new InvalidOperationException($"{blockName}: в креде нет поля connectionString");
        var connection = ctx.Db.Create(provider, connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    /// <summary>Параметры запроса: строковые значения — выражения/интерполяция (§1.4),
    /// в SQL попадают только через ADO.NET-параметры (анти-инъекция §4.14).</summary>
    public static void ApplyParameters(BlockContext ctx, DbCommand command, JsonObject? parameters)
    {
        if (parameters is null) return;
        var engine = new ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        foreach (var (name, node) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@" + name;
            parameter.Value = ParamValue(
                node is JsonValue value && value.TryGetValue<string>(out var template)
                    ? engine.EvaluateToNode(template, ectx)
                    : node);
            command.Parameters.Add(parameter);
        }
    }

    public static int TimeoutSeconds(BlockContext ctx)
        => (int)((ctx.Config.Get<int?>("commandTimeoutMs") ?? 30_000) / 1000);

    /// <summary>JsonNode → значение параметра ADO.NET (анти-инъекция: только через параметры §4.14).</summary>
    public static object ParamValue(JsonNode? node) => node switch
    {
        null => DBNull.Value,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<decimal>(out var m) => m,
        JsonValue v when v.TryGetValue<int>(out var i) => i,
        _ => node.ToJsonString(),
    };

    /// <summary>Значение БД → JsonNode для item (§4.14 DB-01).</summary>
    public static JsonNode? ToJsonNode(object? value) => value switch
    {
        null or DBNull => null,
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        decimal m => JsonValue.Create(m),
        string s => JsonValue.Create(s),
        DateTime dt => JsonValue.Create(dt.ToString("O")),
        DateTimeOffset dto => JsonValue.Create(dto.ToString("O")),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        _ => JsonValue.Create(value.ToString()),
    };
}
