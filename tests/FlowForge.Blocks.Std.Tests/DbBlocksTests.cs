using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>DB-01/02/09/10 на SQLite (§4.14): параметризация, maxRows, анти-инъекция, upsert.</summary>
public sealed class DbBlocksTests
{
    private sealed class TempDb : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "ff-db-" + Guid.NewGuid().ToString("N") + ".sqlite");

        public void Execute(string sql)
        {
            using var connection = new SqliteConnection("Data Source=" + Path);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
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

    private static async Task<BlockContext> DbCtx(JsonObject? config, TempDb db, IReadOnlyList<Item>? items = null)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "Data Source=" + db.Path,
        });
        return TestBlocks.Ctx(config, items, credentials: hub, db: new SqliteProviderFactory());
    }

    private static TempDb SeededPeople()
    {
        var db = new TempDb();
        db.Execute("""
            CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT, age INTEGER);
            INSERT INTO people (name, age) VALUES ('Ada', 36), ('Bob', 25), ('Cid', 44);
            """);
        return db;
    }

    [Fact]
    public async Task SqlQuery_maps_rows_to_items()
    {
        using var db = SeededPeople();
        var block = new SqlQueryBlock();

        var result = await block.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "query": "SELECT name, age FROM people ORDER BY id" }
            """), db), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Equal(3, rows.Count);
        Assert.Equal("Ada", rows[0].Json["name"]!.ToString());
        Assert.Equal(36L, (long)rows[0].Json["age"]!);
    }

    [Fact]
    public async Task SqlQuery_respects_maxRows_and_marks_truncation()
    {
        using var db = SeededPeople();
        var block = new SqlQueryBlock();

        var result = await block.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "query": "SELECT name FROM people ORDER BY id", "maxRows": 2 }
            """), db), CancellationToken.None);

        var rows = TestBlocks.Output(result);
        Assert.Equal(2, rows.Count);
        Assert.True((bool)rows[^1].Json["truncated"]!);
    }

    [Fact]
    public async Task SqlQuery_is_injection_proof()
    {
        using var db = SeededPeople();
        var block = new SqlQueryBlock();

        var result = await block.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            {
              "provider": "sqlite",
              "credential": "cred://db",
              "query": "SELECT name FROM people WHERE name = @name",
              "parameters": { "name": "'; DROP TABLE people;--" }
            }
            """), db), CancellationToken.None);
        Assert.Empty(TestBlocks.Output(result));

        // таблица жива: инъекция — значение параметра, не часть SQL (§4.14)
        var scalar = await new ExecuteScalarBlock().ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "sql": "SELECT COUNT(*) FROM people" }
            """), db), CancellationToken.None);
        Assert.Equal(3L, (long)TestBlocks.Output(scalar)[0].Json["value"]!);
    }

    [Fact]
    public async Task SqlExecute_insert_update_delete()
    {
        using var db = SeededPeople();
        var execute = new SqlExecuteBlock();

        var insert = await execute.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "sql": "INSERT INTO people (name, age) VALUES (@name, @age)", "parameters": { "name": "Dan", "age": "={{ 19 }}" } }
            """), db), CancellationToken.None);
        Assert.Equal(1, (int)TestBlocks.Output(insert)[0].Json["rowsAffected"]!);

        var update = await execute.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "sql": "UPDATE people SET age = age + 1 WHERE age < @limit", "parameters": { "limit": "={{ 30 }}" } }
            """), db), CancellationToken.None);
        Assert.Equal(2, (int)TestBlocks.Output(update)[0].Json["rowsAffected"]!);

        var delete = await execute.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "sql": "DELETE FROM people WHERE name = @name", "parameters": { "name": "Cid" } }
            """), db), CancellationToken.None);
        Assert.Equal(1, (int)TestBlocks.Output(delete)[0].Json["rowsAffected"]!);

        var scalar = await new ExecuteScalarBlock().ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "sql": "SELECT COUNT(*) FROM people" }
            """), db), CancellationToken.None);
        Assert.Equal(3L, (long)TestBlocks.Output(scalar)[0].Json["value"]!);
    }

    [Fact]
    public async Task Upsert_inserts_then_updates_on_key_conflict()
    {
        using var db = SeededPeople();
        var upsert = new UpsertBlock();
        var query = new SqlQueryBlock();

        await upsert.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "table": "people", "keyColumns": ["id"], "values": { "id": "={{ 10 }}", "name": "Eve", "age": "={{ 20 }}" } }
            """), db), CancellationToken.None);
        var afterInsert = await query.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "query": "SELECT name, age FROM people WHERE id = 10" }
            """), db), CancellationToken.None);
        Assert.Equal("Eve", TestBlocks.Output(afterInsert)[0].Json["name"]!.ToString());

        await upsert.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "table": "people", "keyColumns": ["id"], "values": { "id": "={{ 10 }}", "name": "Eve2", "age": "={{ 21 }}" } }
            """), db), CancellationToken.None);
        var afterUpdate = await query.ExecuteAsync(await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "query": "SELECT name, age FROM people WHERE id = 10" }
            """), db), CancellationToken.None);
        var row = TestBlocks.Output(afterUpdate)[0];
        Assert.Equal("Eve2", row.Json["name"]!.ToString());
        Assert.Equal(21L, (long)row.Json["age"]!);
    }

    [Fact]
    public async Task Upsert_rejects_invalid_identifiers()
    {
        using var db = SeededPeople();
        var upsert = new UpsertBlock();
        var ctx = await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "table": "people; DROP TABLE people", "keyColumns": ["id"], "values": { "id": "={{ 1 }}", "name": "x" } }
            """), db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => upsert.ExecuteAsync(ctx, CancellationToken.None));
    }

    [Fact]
    public async Task Upsert_requires_key_columns_in_values()
    {
        using var db = SeededPeople();
        var upsert = new UpsertBlock();
        var ctx = await DbCtx(TestBlocks.Json("""
            { "provider": "sqlite", "credential": "cred://db", "table": "people", "keyColumns": ["id"], "values": { "name": "x" } }
            """), db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => upsert.ExecuteAsync(ctx, CancellationToken.None));
    }
}
