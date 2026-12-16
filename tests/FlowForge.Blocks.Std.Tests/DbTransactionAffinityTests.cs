using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.2f — транзакционная аффинность (§4.1): DbLease наследует ambient,
/// owned-лизинг не затрагивает ambient-соединение.</summary>
public sealed class DbTransactionAffinityTests
{
    private sealed class TempDb : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "ff-db-" + Guid.NewGuid().ToString("N") + ".sqlite");

        public int Count(string sql)
        {
            using var connection = new SqliteConnection("Data Source=" + Path);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt32(command.ExecuteScalar());
        }

        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }

    private sealed class SqliteProviderFactory : IDbProviderFactory
    {
        public DbConnection Create(string provider, string connectionString)
            => provider == "sqlite"
                ? new SqliteConnection(connectionString)
                : throw new NotSupportedException("провайдер не поддерживается в тестах: " + provider);
    }

    private static async Task<ICredentialResolver> HubAsync(string path)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "Data Source=" + path,
        });
        return hub;
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;

    [Fact]
    public async Task Ambient_transaction_commit_persists_all_blocks()
    {
        using var db = new TempDb();
        db.Count("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        var hub = await HubAsync(db.Path);
        var factory = new SqliteProviderFactory();

        var ambientConnection = factory.Create("sqlite", "Data Source=" + db.Path);
        ambientConnection.Open();
        var ambientTransaction = ambientConnection.BeginTransaction();
        using (AmbientDbTransactions.Begin("sqlite", "cred://db", ambientConnection, ambientTransaction))
        {
            var execute = new SqlExecuteBlock();
            await execute.ExecuteAsync(TestBlocks.Ctx(Config("""
                { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "first" } }
                """), credentials: hub, db: factory), CancellationToken.None);
            await execute.ExecuteAsync(TestBlocks.Ctx(Config("""
                { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "second" } }
                """), credentials: hub, db: factory), CancellationToken.None);
        }   // блоки завершились, но lease не закрыл ambient — commit делает владелец
        await ambientTransaction.CommitAsync();

        Assert.Equal(2, db.Count("SELECT COUNT(*) FROM t"));   // оба INSERT в одной транзакции
    }

    [Fact]
    public async Task Ambient_transaction_rollback_discards_all_blocks()
    {
        using var db = new TempDb();
        db.Count("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        var hub = await HubAsync(db.Path);
        var factory = new SqliteProviderFactory();

        var ambientConnection = factory.Create("sqlite", "Data Source=" + db.Path);
        ambientConnection.Open();
        var ambientTransaction = ambientConnection.BeginTransaction();
        using (AmbientDbTransactions.Begin("sqlite", "cred://db", ambientConnection, ambientTransaction))
        {
            await new SqlExecuteBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
                { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "x" } }
                """), credentials: hub, db: factory), CancellationToken.None);
        }
        await ambientTransaction.RollbackAsync();   // падение региона → откат

        Assert.Equal(0, db.Count("SELECT COUNT(*) FROM t"));
    }

    [Fact]
    public async Task No_ambient_opens_owned_connection()
    {
        using var db = new TempDb();
        db.Count("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        var hub = await HubAsync(db.Path);

        var result = await new SqlExecuteBlock().ExecuteAsync(TestBlocks.Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db",
              "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "own" } }
            """), credentials: hub, db: new SqliteProviderFactory()), CancellationToken.None);

        var affected = result.EffectivePorts["main"].Single().Json["rowsAffected"];
        Assert.Equal(1, Convert.ToInt32(affected!.ToString()));   // 1 строка вставлена
        Assert.Equal(1, db.Count("SELECT COUNT(*) FROM t"));   // owned: autocommit
    }
}
