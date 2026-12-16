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

    /// <summary>Лизинг соединения (§4.1): если внутри региона DB.DbTransaction есть
    /// ambient-транзакция с тем же provider+credential — используем её соединение
    /// и транзакцию (без dispose: владелец — регион). Иначе своё соединение (owned).</summary>
    public readonly record struct DbLease(DbConnection Connection, DbTransaction? Transaction, bool Owned) : IAsyncDisposable
    {
        /// <summary>Команда с подключением к ambient-транзакции (ADO enlist).</summary>
        public DbCommand CreateCommand()
        {
            var command = Connection.CreateCommand();
            command.Transaction = Transaction;
            return command;
        }

        /// <summary>Транзакция лизинга: ambient → no-op commit/rollback (владеет регион);
        /// owned → настоящая BEGIN/COMMIT (§4.1).</summary>
        public readonly record struct LeaseTransaction(
            DbTransaction Transaction, bool OwnedByLease) : IAsyncDisposable
        {
            public Task CommitAsync(CancellationToken ct = default)
                => OwnedByLease ? Transaction.CommitAsync(ct) : Task.CompletedTask;

            public Task RollbackAsync(CancellationToken ct = default)
                => OwnedByLease ? Transaction.RollbackAsync(ct) : Task.CompletedTask;

            public ValueTask DisposeAsync()
                => OwnedByLease ? Transaction.DisposeAsync() : ValueTask.CompletedTask;
        }

        /// <summary>Начать транзакцию: внутри региона DB.DbTransaction возвращает
        /// ambient (no-op commit), иначе — новую на owned-соединении.</summary>
        public async ValueTask<LeaseTransaction> BeginTransactionAsync(CancellationToken ct)
            => Transaction is { } ambient
                ? new LeaseTransaction(ambient, OwnedByLease: false)
                : new LeaseTransaction(await Connection.BeginTransactionAsync(ct), OwnedByLease: true);

        public async ValueTask DisposeAsync()
        {
            if (Owned)
                await Connection.DisposeAsync();
        }
    }

    public static async Task<DbLease> OpenConnectionAsync(
        BlockContext ctx, string blockName, string provider, string credentialRef, CancellationToken ct)
    {
        if (AmbientDbTransactions.TryGet(provider, credentialRef, out var connection, out var transaction))
            return new DbLease(connection, transaction, Owned: false);   // регион владеет

        var credential = await ctx.Credentials.ResolveAsync(credentialRef, ct);
        var connectionString = credential["connectionString"]
            ?? throw new InvalidOperationException($"{blockName}: в креде нет поля connectionString");
        var owned = ctx.Db.Create(provider, connectionString);
        await owned.OpenAsync(ct);
        return new DbLease(owned, null, Owned: true);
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
