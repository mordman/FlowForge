using System.Data.Common;
using System.Text.Json.Nodes;

namespace FlowForge.Blocks.Std;

/// <summary>DB-24 AdvisoryLock: координационный лок (pg: pg_advisory_lock; sqlite: BEGIN IMMEDIATE-эмуляция) (§4.14).</summary>
[Block("DB.AdvisoryLock", "1.0.0", Category = "DB", DisplayName = "AdvisoryLock (координация)")]
public sealed class AdvisoryLockBlock : IBlock
{
    public string TypeId => "DB.AdvisoryLock";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "key": { "type": "string", "title": "Ключ лока (выражение → int64)" },
            "holdMs": { "type": "integer", "default": 1000, "title": "Сколько держать лок" },
            "commandTimeoutMs": { "type": "integer", "default": 5000 }
          },
          "required": ["provider", "credential", "key"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var keyTemplate = ctx.Config.Get<string>("key")
            ?? throw new InvalidOperationException("DB.AdvisoryLock: config.key обязателен");
        var holdMs = Math.Max(0, ctx.Config.Get<int?>("holdMs") ?? 1_000);
        var engine = new FlowForge.Expressions.ExpressionEngine();
        var ectx = ExpressionBridge.Context(ctx, ctx.Input.Items.FirstOrDefault());
        var keyNode = engine.EvaluateToNode(keyTemplate, ectx)
            ?? throw new InvalidOperationException("DB.AdvisoryLock: key должен быть числом");
        var key = keyNode is JsonValue value && value.TryGetValue<long>(out var longKey)
            ? longKey
            : Convert.ToInt64(keyNode.ToString());

        await using var lease = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var dialect = DbDialectExtensions.DialectOf(provider);
        var started = DateTimeOffset.UtcNow;
        DbTransaction? emulation = null;
        try
        {
            if (dialect == DbDialect.Sqlite)
            {
                if (lease.Transaction is null)
                {
                    // эмуляция: эксклюзивная транзакция держит лок на файле БД
                    // (внутри региона DB.DbTransaction лок уже держит ambient-транзакция)
                    emulation = await lease.Connection.BeginTransactionAsync(
                        System.Data.IsolationLevel.Serializable, ct);
                    await using var probe = lease.CreateCommand();
                    probe.Transaction = emulation;
                    probe.CommandText = "SELECT 1";
                    await probe.ExecuteNonQueryAsync(ct);
                }
            }
            else
            {
                await using (var acquire = lease.CreateCommand())
                {
                    acquire.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
                    acquire.CommandText = "SELECT pg_advisory_lock(@key)";
                    var keyParameter = acquire.CreateParameter();
                    keyParameter.ParameterName = "@key";
                    keyParameter.Value = key;
                    acquire.Parameters.Add(keyParameter);
                    await acquire.ExecuteNonQueryAsync(ct);
                }

                await Task.Delay(holdMs, ct);
                await using var release = lease.CreateCommand();
                release.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
                release.CommandText = "SELECT pg_advisory_unlock(@key)";
                var releaseParameter = release.CreateParameter();
                releaseParameter.ParameterName = "@key";
                releaseParameter.Value = key;
                release.Parameters.Add(releaseParameter);
                await release.ExecuteNonQueryAsync(ct);
            }

            if (emulation is not null)
                await Task.Delay(holdMs, ct);   // держим эксклюзив окна holdMs (эмуляция)

            return new BlockResult(new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject
                {
                    ["acquired"] = true,
                    ["key"] = key,
                    ["heldMs"] = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds,
                })],
            });
        }
        finally
        {
            if (emulation is not null)
                await emulation.CommitAsync(ct);
        }
    }
}

/// <summary>DB-25 DeadlockRetry: обёртка повтора SQL при deadlock/serialization failure (§4.14).</summary>
[Block("DB.DeadlockRetry", "1.0.0", Category = "DB", DisplayName = "DeadlockRetry (повтор при deadlock)")]
public sealed class DeadlockRetryBlock : IBlock
{
    public string TypeId => "DB.DeadlockRetry";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "sql": { "type": "string" },
            "parameters": { "type": "object", "additionalProperties": { "type": "string" } },
            "maxAttempts": { "type": "integer", "default": 3, "minimum": 1 },
            "backoffMs": { "type": "integer", "default": 200, "title": "Экспоненциальный старт" },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "sql"]
        }
        """));

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var sql = ctx.Config.Get<string>("sql")
            ?? throw new InvalidOperationException("DB.DeadlockRetry: config.sql обязателен");
        var maxAttempts = Math.Max(1, ctx.Config.Get<int?>("maxAttempts") ?? 3);
        var backoffMs = Math.Max(0, ctx.Config.Get<int?>("backoffMs") ?? 200);

        await using var lease = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);
        var attempt = 0;
        long affected = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempt++;
            try
            {
                await using var command = lease.CreateCommand();
                command.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
                command.CommandText = sql;
                DbBlockSupport.ApplyParameters(ctx, command, ctx.Config["parameters"] as JsonObject);
                affected = await command.ExecuteNonQueryAsync(ct);
                break;
            }
            catch (DbException ex) when (DbDialectExtensions.IsDeadlock(ex) && attempt < maxAttempts)
            {
                await Task.Delay((int)Math.Min(backoffMs * (1L << (attempt - 1)), 30_000), ct);   // экспонента
            }
        }

        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["affected"] = affected, ["attempts"] = attempt })],
        });
    }
}

/// <summary>DB-29 SequenceNext: следующее значение последовательности (pg: nextval; sqlite: атомарная таблица-эмуляция) (§4.14).</summary>
[Block("DB.SequenceNext", "1.0.0", Category = "DB", DisplayName = "SequenceNext (последовательность)")]
public sealed class SequenceNextBlock : IBlock
{
    public string TypeId => "DB.SequenceNext";
    public string Version => "1.0.0";

    public BlockSchema Schema => new(TypeId, Version, BlockSchemas.Parse("""
        {
          "type": "object",
          "properties": {
            "provider": { "type": "string" },
            "credential": { "type": "string" },
            "sequence": { "type": "string" },
            "count": { "type": "integer", "default": 1, "minimum": 1 },
            "commandTimeoutMs": { "type": "integer", "default": 30000 }
          },
          "required": ["provider", "credential", "sequence"]
        }
        """));

    public const string EmulationTable = "_ff_sequences";

    public async Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var (provider, credentialRef) = DbBlockSupport.ResolveConnection(ctx, TypeId);
        var sequence = ctx.Config.Get<string>("sequence")
            ?? throw new InvalidOperationException("DB.SequenceNext: config.sequence обязателен");
        var count = Math.Max(1, ctx.Config.Get<int?>("count") ?? 1);
        var dialect = DbDialectExtensions.DialectOf(provider);

        await using var lease = await DbBlockSupport.OpenConnectionAsync(ctx, TypeId, provider, credentialRef, ct);

        if (dialect == DbDialect.Sqlite)
        {
            await using (var seed = lease.CreateCommand())
            {
                seed.CommandText = $"CREATE TABLE IF NOT EXISTS {dialect.QuoteIdentifier(EmulationTable)} "
                    + "(name TEXT PRIMARY KEY, value INTEGER NOT NULL)";
                await seed.ExecuteNonQueryAsync(ct);
            }

            var values = new List<Item>();
            for (var i = 0; i < count; i++)
            {
                await using var next = lease.CreateCommand();
                next.CommandTimeout = DbBlockSupport.TimeoutSeconds(ctx);
                next.CommandText = $"INSERT INTO {dialect.QuoteIdentifier(EmulationTable)} (name, value) "
                    + "VALUES (@name, 1) ON CONFLICT(name) DO UPDATE SET value = value + 1 "
                    + "RETURNING value";
                var name = next.CreateParameter();
                name.ParameterName = "@name";
                name.Value = sequence;
                next.Parameters.Add(name);
                var value = Convert.ToInt64(await next.ExecuteScalarAsync(ct));
                values.Add(new Item(new JsonObject { ["sequence"] = sequence, ["value"] = value }));
            }

            return new BlockResult(new Dictionary<string, List<Item>> { ["main"] = values });
        }

        await using var pgCommand = lease.CreateCommand();
        pgCommand.CommandText = "SELECT nextval(@name)";
        var parameter = pgCommand.CreateParameter();
        parameter.ParameterName = "@name";
        parameter.Value = sequence;
        pgCommand.Parameters.Add(parameter);
        var pgValue = Convert.ToInt64(await pgCommand.ExecuteScalarAsync(ct));
        return new BlockResult(new Dictionary<string, List<Item>>
        {
            ["main"] = [new Item(new JsonObject { ["sequence"] = sequence, ["value"] = pgValue })],
        });
    }
}
