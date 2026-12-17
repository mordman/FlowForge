using System.Data.Common;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>M2.1b — DB-данные (§4.14): BulkCopy/Export, CopyTable, SyncTables SCD1, DbMigration, Backup/Restore, LookupCache.</summary>
public sealed class DbDataBlocksTests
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

        public object Scalar(string sql)
        {
            using var connection = new SqliteConnection("Data Source=" + Path);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteScalar()!;
        }

        public void Dispose()
        {
            try { File.Delete(Path); } catch (IOException) { }
        }
    }

    /// <summary>In-memory IFileStorage: для BulkExport/DbMigration/Backup/Restore.</summary>
    private sealed class MemoryFiles : IFileStorage
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public string Root => "/";

        public Task<Stream> ReadAsync(string path, CancellationToken ct)
            => Files.TryGetValue(path, out var bytes)
                ? Task.FromResult<Stream>(new MemoryStream(bytes))
                : throw new FileNotFoundException(path);

        public async Task WriteAsync(string path, Stream content, CancellationToken ct)
        {
            using var memory = new MemoryStream();
            await content.CopyToAsync(memory, ct);
            Files[path] = memory.ToArray();
        }


        public Task CopyAsync(string from, string to, CancellationToken ct)
        {
            Files[to] = Files[from];
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, CancellationToken ct)
        {
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(Files.ContainsKey(path));
        public Task AppendAsync(string path, Stream content, CancellationToken ct) => Task.CompletedTask;
        public Task MoveAsync(string fromPath, string toPath, CancellationToken ct) => Task.CompletedTask;
        public Task<FileEntry?> InfoAsync(string path, CancellationToken ct) => Task.FromResult<FileEntry?>(null);
        public Task CreateFolderAsync(string path, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<FileEntry>>(
                [.. Files.Where(kv => kv.Key.StartsWith(folder, StringComparison.Ordinal))
                    .Select(kv => new FileEntry(kv.Key, Path.GetFileName(kv.Key), kv.Value.Length, DateTimeOffset.MinValue))]);
    }

    private sealed class SqliteProviderFactory : IDbProviderFactory
    {
        public DbConnection Create(string provider, string connectionString)
            => new SqliteConnection(connectionString);
    }

    private static async Task<BlockContext> Ctx(
        JsonObject config, TempDb db, IReadOnlyList<Item>? items = null)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "Data Source=" + db.Path,
        });
        return TestBlocks.Ctx(config, items, credentials: hub, db: new SqliteProviderFactory());
    }

    private static List<Item> Run(BlockResult result) => [.. result.EffectivePorts["main"]];

    private static Item ItemOf(string json) => new((JsonNode.Parse(json) as JsonObject)!);

    [Fact]
    public async Task BulkCopy_inserts_items_in_batches()
    {
        using var db = new TempDb();
        db.Execute("CREATE TABLE rates (id INTEGER, name TEXT)");
        var block = new BulkCopyBlock();
        var items = Enumerable.Range(0, 25)
            .Select(i => ItemOf($$"""{"id": {{i}}, "name": "r{{i}}"}"""))
            .ToList();

        var result = Run(await block.ExecuteAsync(
            await Ctx(Config("""{ "provider": "sqlite", "credential": "cred://db", "table": "rates", "batchSize": 7 }"""),
                db, items), CancellationToken.None));
        Assert.Equal(25, (int)result[0].Json["inserted"]!);
        Assert.Equal(25L, (long)db.Scalar("SELECT COUNT(*) FROM rates")!);
        Assert.Equal("r24", (string)db.Scalar("SELECT name FROM rates WHERE id = 24")!);
    }

    [Fact]
    public async Task BulkExport_writes_csv_with_header_and_rows()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT);
            INSERT INTO people (name) VALUES ('Ada'), ('Bob');
            """);
        var files = new MemoryFiles();
        var block = new BulkExportBlock(files);
        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db",
              "query": "SELECT id, name FROM people WHERE name != @skip",
              "parameters": { "skip": "={{ 'zz' }}" }, "path": "/out/people.csv" }
            """), db), CancellationToken.None));

        Assert.Equal(2L, (long)result[0].Json["rows"]!);
        var csv = Encoding.UTF8.GetString(files.Files["/out/people.csv"]);
        Assert.Contains("id;name", csv);
        Assert.Contains("Ada", csv);
        Assert.Contains("Bob", csv);
    }

    [Fact]
    public async Task CopyTable_copies_with_where_and_truncate()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE src (id INTEGER PRIMARY KEY, v TEXT);
            CREATE TABLE dst (id INTEGER PRIMARY KEY, v TEXT);
            INSERT INTO src (v) VALUES ('a'), ('b'), ('c');
            INSERT INTO dst (v) VALUES ('old');
            """);
        var block = new CopyTableBlock();
        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "sourceTable": "src",
              "targetTable": "dst", "where": "v != 'c'", "truncateTarget": true }
            """), db), CancellationToken.None));

        Assert.Equal(2, (int)result[0].Json["copied"]!);
        Assert.Equal(2L, (long)db.Scalar("SELECT COUNT(*) FROM dst")!);
        Assert.Null(db.Scalar("SELECT v FROM dst WHERE v = 'old'") == DBNull.Value ? null : db.Scalar("SELECT v FROM dst WHERE v = 'old'"));
    }

    [Fact]
    public async Task SyncTables_scd1_inserts_updates_and_deletes()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE src (id INTEGER PRIMARY KEY, v TEXT);
            CREATE TABLE dst (id INTEGER PRIMARY KEY, v TEXT);
            INSERT INTO src (id, v) VALUES (1, 'a-new'), (2, 'b'), (3, 'c');
            INSERT INTO dst (id, v) VALUES (1, 'a-old'), (2, 'b'), (9, 'gone');
            """);
        var block = new SyncTablesBlock();
        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "sourceTable": "src",
              "targetTable": "dst", "keyField": "id", "deleteMissing": true }
            """), db), CancellationToken.None));

        Assert.Equal(1L, (long)result[0].Json["inserted"]!);   // id=3
        Assert.Equal(1L, (long)result[0].Json["updated"]!);     // id=1
        Assert.Equal(1L, (long)result[0].Json["deleted"]!);     // id=9
        Assert.Equal(3L, (long)db.Scalar("SELECT COUNT(*) FROM dst")!);
        Assert.Equal("a-new", (string)db.Scalar("SELECT v FROM dst WHERE id = 1")!);
    }

    [Fact]
    public async Task SyncTables_keeps_missing_without_flag()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE src (id INTEGER PRIMARY KEY, v TEXT);
            CREATE TABLE dst (id INTEGER PRIMARY KEY, v TEXT);
            INSERT INTO src (id, v) VALUES (1, 'a');
            INSERT INTO dst (id, v) VALUES (1, 'a'), (9, 'kept');
            """);
        var block = new SyncTablesBlock();
        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "sourceTable": "src",
              "targetTable": "dst", "keyField": "id" }
            """), db), CancellationToken.None));

        Assert.Equal(0L, (long)result[0].Json["deleted"]!);
        Assert.Equal(2L, (long)db.Scalar("SELECT COUNT(*) FROM dst")!);
        Assert.Equal("kept", (string)db.Scalar("SELECT v FROM dst WHERE id = 9")!);
    }

    [Fact]
    public async Task DbMigration_applies_scripts_once_with_journal_and_dry_run()
    {
        using var db = new TempDb();
        var files = new MemoryFiles();
        await files.WriteAsync("/migrations/001-init.sql",
            new MemoryStream(Encoding.UTF8.GetBytes("CREATE TABLE t1 (id INTEGER PRIMARY KEY);")), default);
        await files.WriteAsync("/migrations/002-seed.sql",
            new MemoryStream(Encoding.UTF8.GetBytes("INSERT INTO t1 (id) VALUES (1);")), default);

        var block = new DbMigrationBlock(files);
        var dry = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "scriptsFolder": "/migrations", "dryRun": true }
            """), db), CancellationToken.None));
        Assert.Equal(2, dry.Count);   // оба pending

        var applied = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "scriptsFolder": "/migrations" }
            """), db), CancellationToken.None));
        Assert.Equal(2, applied.Count);
        Assert.Equal(1L, (long)db.Scalar("SELECT COUNT(*) FROM t1")!);

        var rerun = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "scriptsFolder": "/migrations" }
            """), db), CancellationToken.None));
        Assert.Empty(rerun);   // журнал: повторно ничего не применяется
        Assert.Equal(1L, (long)db.Scalar("SELECT COUNT(*) FROM t1")!);
    }

    [Fact]
    public async Task Backup_and_Restore_round_trip_data()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE keep (id INTEGER PRIMARY KEY, v TEXT);
            INSERT INTO keep (v) VALUES ('x'), ('y');
            """);
        var files = new MemoryFiles();
        var backup = new BackupDatabaseBlock(files);
        var backupResult = Run(await backup.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "path": "/backups/db.sql" }
            """), db), CancellationToken.None));
        Assert.Equal(1, (int)backupResult[0].Json["tables"]!);
        Assert.Equal(2L, (long)backupResult[0].Json["rows"]!);

        db.Execute("DROP TABLE keep;");   // «авария» — таблица удалена

        var restore = new RestoreDatabaseBlock(files);
        var restoreResult = Run(await restore.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "path": "/backups/db.sql", "confirm": true }
            """), db), CancellationToken.None));
        Assert.True((bool)restoreResult[0].Json["restored"]!);
        Assert.Equal(2L, (long)db.Scalar("SELECT COUNT(*) FROM keep")!);
        Assert.Equal("y", (string)db.Scalar("SELECT v FROM keep WHERE id = 2")!);
    }

    [Fact]
    public async Task Restore_requires_confirmation()
    {
        using var db = new TempDb();
        var files = new MemoryFiles();
        var block = new RestoreDatabaseBlock(files);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await block.ExecuteAsync(
            await Ctx(Config("""{ "provider": "sqlite", "credential": "cred://db", "path": "/x.sql" }"""),
                db), CancellationToken.None));
    }

    [Fact]
    public async Task LookupCache_annotates_items_with_default_on_miss()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE regions (code TEXT PRIMARY KEY, name TEXT);
            INSERT INTO regions (code, name) VALUES ('MSK', 'Москва'), ('SPB', 'Питер');
            """);
        var block = new LookupCacheBlock();
        var items = new List<Item>
        {
            ItemOf("""{"code": "MSK"}"""),
            ItemOf("""{"code": "XXX"}"""),
        };
        var annotated = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "regions",
              "keyField": "code", "valueField": "name", "outputField": "region" }
            """), db, items), CancellationToken.None));

        Assert.Equal("Москва", (string)annotated[0].Json["region"]!);
        Assert.Null((string?)annotated[1].Json["region"]);
    }

    [Fact]
    public async Task LookupCache_uses_default_value_on_miss()
    {
        using var db = new TempDb();
        db.Execute("CREATE TABLE dict (k TEXT PRIMARY KEY, v TEXT);");
        var block = new LookupCacheBlock();
        var annotated = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "dict",
              "keyField": "k", "valueField": "v", "itemKeyField": "k", "defaultValue": "нет-данных" }
            """), db, [ItemOf("""{"k": "any"}""")]), CancellationToken.None));
        Assert.Equal("нет-данных", (string)annotated[0].Json["v"]!);
    }

    private static JsonObject Config(string json) => (JsonNode.Parse(json) as JsonObject)!;
}
