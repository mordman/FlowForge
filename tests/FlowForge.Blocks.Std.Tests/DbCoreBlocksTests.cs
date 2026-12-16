using System.Data;
using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Credentials;
using Microsoft.Data.Sqlite;
using Xunit;

namespace FlowForge.Blocks.Std.Tests;

/// <summary>
/// M2.1a — DB-группа, ядро (15 блоков §4.14): реальные тесты на SQLite,
/// форма PG-команд — через fake-ADO (полный Testcontainers-PG — матрица §16, M5).
/// </summary>
public sealed class DbCoreBlocksTests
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

    private sealed class SqliteProviderFactory : IDbProviderFactory
    {
        public DbConnection Create(string provider, string connectionString)
            => provider == "sqlite"
                ? new SqliteConnection(connectionString)
                : throw new NotSupportedException("провайдер не поддерживается в тестах: " + provider);
    }

    private static async Task<BlockContext> Ctx(
        JsonObject? config, TempDb? db = null, IReadOnlyList<Item>? items = null,
        IDbProviderFactory? dbFactory = null)
    {
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = db is null ? "Data Source=:memory:" : "Data Source=" + db.Path,
        });
        return TestBlocks.Ctx(config, items, credentials: hub, db: dbFactory ?? new SqliteProviderFactory());
    }

    private static TempDb SeededInvoices()
    {
        var db = new TempDb();
        db.Execute("""
            CREATE TABLE invoices (id INTEGER PRIMARY KEY, amount INTEGER, inn TEXT);
            INSERT INTO invoices (amount, inn) VALUES (100, '7707083893'), (-50, '1111111111'),
                (200, '7830002293'), (-10, '2222222222'), (300, '7707083893'), (-1, '3333333333');
            """);
        return db;
    }

    private static List<Item> Run(BlockResult result) => [.. result.EffectivePorts["main"]];

    // ── StoredProc ───────────────────────────────────────────────────────

    [Fact]
    public async Task StoredProc_sqlite_rejects_with_clear_error()
    {
        using var db = SeededInvoices();
        var ctx = await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "procedure": "my_proc" }
            """), db);
        var block = new StoredProcBlock();
        await Assert.ThrowsAsync<NotSupportedException>(() => block.ExecuteAsync(ctx, CancellationToken.None));
    }

    [Fact]
    public async Task StoredProc_pg_command_shape_is_call_with_quoted_name_and_parameters()
    {
        var factory = new FakeProviderFactory();
        var ctx = await Ctx(Config("""
            { "provider": "postgres", "credential": "cred://db", "procedure": "charge",
              "parameters": { "invoice": "={{ 42 }}", "amount": "={{ 100 }}" } }
            """), dbFactory: factory);
        var block = new StoredProcBlock();
        await block.ExecuteAsync(ctx, CancellationToken.None);

        var command = Assert.IsType<FakeCommand>(factory.Connection!.LastCommand);
        Assert.Equal("""CALL "charge"(@invoice, @amount)""", command.CommandText);
        Assert.Equal(2, command.Parameters.Count);
        Assert.Equal("@invoice", ((FakeParameter)command.Parameters[0]!).ParameterName);
    }

    // ── DeleteRows ──────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteRows_dry_run_and_batched_delete()
    {
        using var db = SeededInvoices();
        var block = new DeleteRowsBlock();

        var dry = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices",
              "where": "amount < 0", "dryRun": true }
            """), db), CancellationToken.None));
        Assert.Equal(3L, (long)dry[0].Json["toDelete"]!);   // -50, -10, -1
        Assert.Equal(6L, (long)db.Scalar("SELECT COUNT(*) FROM invoices")!);

        var deleted = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices",
              "where": "amount < 0", "batchSize": 2 }
            """), db), CancellationToken.None));
        Assert.Equal(3L, (long)deleted[0].Json["deleted"]!);
        Assert.Equal(3L, (long)db.Scalar("SELECT COUNT(*) FROM invoices")!);
    }

    [Fact]
    public async Task DeleteRows_without_where_requires_confirmation()
    {
        using var db = SeededInvoices();
        var block = new DeleteRowsBlock();
        var ctx = await Ctx(Config(
            """{ "provider": "sqlite", "credential": "cred://db", "table": "invoices" }"""), db);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(ctx, CancellationToken.None));
        Assert.Contains("confirmAll", error.Message);

        var all = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices", "confirmAll": true }
            """), db), CancellationToken.None));
        Assert.Equal(6L, (long)all[0].Json["deleted"]!);
        Assert.Equal(0L, (long)db.Scalar("SELECT COUNT(*) FROM invoices")!);
    }

    [Fact]
    public async Task DeleteRows_where_with_parameter_is_injection_safe()
    {
        using var db = SeededInvoices();
        var block = new DeleteRowsBlock();
        var deleted = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices",
              "where": "amount < @lim", "parameters": { "lim": "={{ 0 }}" } }
            """), db), CancellationToken.None));
        Assert.Equal(3L, (long)deleted[0].Json["deleted"]!);   // -50, -10, -1 — через параметр
    }

    // ── TableTruncate / TableExists ─────────────────────────────────────

    [Fact]
    public async Task TableTruncate_requires_confirm_and_then_clears()
    {
        using var db = SeededInvoices();
        var block = new TableTruncateBlock();
        var ctx = await Ctx(Config(
            """{ "provider": "sqlite", "credential": "cred://db", "table": "invoices" }"""), db);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => block.ExecuteAsync(ctx, CancellationToken.None));

        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices", "confirm": true }
            """), db), CancellationToken.None));
        Assert.True((bool)result[0].Json["truncated"]!);
        Assert.Equal(6L, (long)result[0].Json["rowsBefore"]!);
        Assert.Equal(0L, (long)db.Scalar("SELECT COUNT(*) FROM invoices")!);
    }

    [Fact]
    public async Task TableExists_branches_on_presence()
    {
        using var db = SeededInvoices();
        var block = new TableExistsBlock();
        var yes = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices" }
            """), db), CancellationToken.None));
        var no = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "nope" }
            """), db), CancellationToken.None));
        Assert.True((bool)yes[0].Json["exists"]!);
        Assert.False((bool)no[0].Json["exists"]!);
    }

    // ── SchemaIntrospect / ExplainPlan / IndexMaintenance ────────────────

    [Fact]
    public async Task SchemaIntrospect_reports_columns_pk_and_indexes()
    {
        using var db = SeededInvoices();
        db.Execute("CREATE INDEX idx_invoices_inn ON invoices(inn)");
        var block = new SchemaIntrospectBlock();
        var tables = Run(await block.ExecuteAsync(await Ctx(Config(
            """{ "provider": "sqlite", "credential": "cred://db" }"""), db), CancellationToken.None));

        var invoices = tables.Single(t => (string?)t.Json["table"] == "invoices");
        var columns = invoices.Json["columns"]!.AsArray();
        var id = columns.Single(c => (string?)c!["name"] == "id");
        Assert.True((bool)id["pk"]!);
        var indexes = invoices.Json["indexes"]!.AsArray();
        Assert.Contains(indexes, i => (string?)i!["name"] == "idx_invoices_inn");
    }

    [Fact]
    public async Task ExplainPlan_returns_plan_rows()
    {
        using var db = SeededInvoices();
        var block = new ExplainPlanBlock();
        var plan = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db",
              "query": "SELECT * FROM invoices WHERE amount > @lim", "parameters": { "lim": "={{ 0 }}" } }
            """), db), CancellationToken.None));
        Assert.NotEmpty(plan);
        Assert.Contains(plan, p => (p.Json["detail"]?.ToString() ?? p.Json["node"]?.ToString() ?? "")
            .Contains("SCAN", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task IndexMaintenance_analyze_and_reindex_complete()
    {
        using var db = SeededInvoices();
        var block = new IndexMaintenanceBlock();
        foreach (var operation in new[] { "analyze", "reindex" })
        {
            var result = Run(await block.ExecuteAsync(await Ctx(Config($$"""
                { "provider": "sqlite", "credential": "cred://db", "operation": "{{operation}}" }
                """), db), CancellationToken.None));
            Assert.True((bool)result[0].Json["done"]!);
        }
    }

    // ── DbHealthCheck / ConnectionTest ───────────────────────────────────

    [Fact]
    public async Task DbHealthCheck_reports_healthy_with_latency()
    {
        using var db = SeededInvoices();
        var block = new DbHealthCheckBlock();
        var health = Run(await block.ExecuteAsync(await Ctx(Config(
            """{ "provider": "sqlite", "credential": "cred://db" }"""), db), CancellationToken.None));
        Assert.True((bool)health[0].Json["healthy"]!);
        Assert.True((long)health[0].Json["latencyMs"]! >= 0);
    }

    [Fact]
    public async Task ConnectionTest_reports_ok_false_without_throwing()
    {
        var block = new ConnectionTestBlock();
        var ok = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db" }
            """), new TempDb()), CancellationToken.None));
        Assert.True((bool)ok[0].Json["ok"]!);

        // несуществующий каталог — SQLite не откроет файл
        var hub = new InMemoryCredentialHub("t-test");
        await hub.UpsertAsync("db", "httpBasic", new Dictionary<string, string>
        {
            ["connectionString"] = "Data Source=/nonexistent-dir-xyz/ff.db",
        });
        var ctx = TestBlocks.Ctx(Config(
            """{ "provider": "sqlite", "credential": "cred://db" }"""), credentials: hub, db: new SqliteProviderFactory());
        var failed = Run(await block.ExecuteAsync(ctx, CancellationToken.None));
        Assert.False((bool)failed[0].Json["ok"]!);
        Assert.NotNull((string?)failed[0].Json["error"]);
    }

    // ── CdcRead ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CdcRead_reads_only_rows_after_cursor_and_reports_next_cursor()
    {
        using var db = SeededInvoices();
        var block = new CdcReadBlock();
        var first = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices", "cursorField": "id" }
            """), db), CancellationToken.None));
        Assert.Equal(7, first.Count);   // 6 строк + мета-item с курсором
        Assert.Equal(6L, (long)first[^1].Json["cursor"]!);

        // ничего нового после курсора
        var second = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices", "cursorField": "id",
              "cursor": "={{ 6 }}" }
            """), db), CancellationToken.None));
        Assert.Empty(second);

        db.Execute("INSERT INTO invoices (amount, inn) VALUES (999, '7707083893'), (1000, '7830002293')");
        var third = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "invoices", "cursorField": "id",
              "cursor": "={{ 6 }}" }
            """), db), CancellationToken.None));
        Assert.Equal(3, third.Count);   // 2 новые + мета
        Assert.Equal(8L, (long)third[^1].Json["cursor"]!);
    }

    // ── AdvisoryLock / DeadlockRetry / SequenceNext ──────────────────────

    [Fact]
    public async Task AdvisoryLock_sqlite_emulation_acquires_and_releases()
    {
        using var db = SeededInvoices();
        var block = new AdvisoryLockBlock();
        for (var i = 0; i < 2; i++)   // последовательно — второй лок доказывает release
        {
            var result = Run(await block.ExecuteAsync(await Ctx(Config("""
                { "provider": "sqlite", "credential": "cred://db", "key": "={{ 100500 }}", "holdMs": 20 }
                """), db), CancellationToken.None));
            Assert.True((bool)result[0].Json["acquired"]!);
            Assert.Equal(100500L, (long)result[0].Json["key"]!);
        }
    }

    [Fact]
    public async Task DeadlockRetry_executes_on_first_attempt_when_no_deadlock()
    {
        using var db = SeededInvoices();
        var block = new DeadlockRetryBlock();
        var result = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db",
              "sql": "UPDATE invoices SET amount = amount WHERE id = @id",
              "parameters": { "id": "={{ 1 }}" } }
            """), db), CancellationToken.None));
        Assert.Equal(1, (int)result[0].Json["attempts"]!);
        Assert.Equal(1L, (long)result[0].Json["affected"]!);
    }

    [Fact]
    public void Deadlock_detector_matches_sqlite_and_pg_signatures()
    {
        Assert.True(DbDialectExtensions.IsDeadlock(FakeDbException("database is locked")));
        Assert.True(DbDialectExtensions.IsDeadlock(FakeDbException("deadlock detected")));
        Assert.True(DbDialectExtensions.IsDeadlock(FakeDbException("serialization failure")));
        Assert.False(DbDialectExtensions.IsDeadlock(FakeDbException("syntax error near FROM")));
    }

    [Fact]
    public async Task SequenceNext_sqlite_emulation_is_monotonic_and_atomic()
    {
        using var db = SeededInvoices();
        var block = new SequenceNextBlock();
        var first = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "sequence": "doc_num", "count": 3 }
            """), db), CancellationToken.None));
        Assert.Equal(new long[] { 1, 2, 3 }, first.Select(i => (long)i.Json["value"]!).ToArray());

        var second = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "sequence": "doc_num", "count": 1 }
            """), db), CancellationToken.None));
        Assert.Equal(4L, (long)second[0].Json["value"]!);
    }

    // ── JsonbQuery / FullTextSearch ──────────────────────────────────────

    [Fact]
    public async Task JsonbQuery_extracts_path_from_json_column()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE docs (id INTEGER PRIMARY KEY, payload TEXT);
            INSERT INTO docs (payload) VALUES
                ('{"customer": {"inn": "7707083893", "name": "Ромашка"}}'),
                ('{"customer": {"inn": "1234567890", "name": "Иванов"}}');
            """);
        var block = new JsonbQueryBlock();
        var values = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "docs",
              "jsonColumn": "payload", "path": "$.customer.inn" }
            """), db), CancellationToken.None));
        Assert.Equal(2, values.Count);
        Assert.Contains(values, v => (string?)v.Json["value"] == "7707083893");
    }

    [Fact]
    public async Task FullTextSearch_finds_rows_with_marked_fallback_method()
    {
        using var db = new TempDb();
        db.Execute("""
            CREATE TABLE pages (id INTEGER PRIMARY KEY, title TEXT, body TEXT);
            INSERT INTO pages (title, body) VALUES
                ('Интеграция', 'счёт-фактура за ноябрь'),
                ('Отчёт', 'сводка за год');
            """);
        var block = new FullTextSearchBlock();
        var found = Run(await block.ExecuteAsync(await Ctx(Config("""
            { "provider": "sqlite", "credential": "cred://db", "table": "pages",
              "columns": ["title", "body"], "searchText": "счёт-фактура" }
            """), db), CancellationToken.None));
        var row = Assert.Single(found);
        Assert.Equal("fallback-like", (string)row.Json["method"]!);
        Assert.Equal("Интеграция", (string)row.Json["title"]!);
    }

    private static JsonObject Config(string json) =>
        (JsonNode.Parse(json) as JsonObject)!;

    // ── fake-ADO: форма команд для диалектов без живого сервера ──────────

    private static DbException FakeDbException(string message) =>
        new SqliteException(message, 1);

    private sealed class FakeProviderFactory : IDbProviderFactory
    {
        public FakeConnection? Connection { get; private set; }

        public DbConnection Create(string provider, string connectionString)
        {
            Connection = new FakeConnection();
            return Connection;
        }
    }

    private sealed class FakeConnection : DbConnection
    {
        public FakeCommand? LastCommand { get; private set; }

        public override string ConnectionString { get; set; } = "";
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "0";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
            => throw new NotSupportedException();

        protected override DbCommand CreateDbCommand()
        {
            LastCommand = new FakeCommand(this);
            return LastCommand;
        }
    }

    private sealed class FakeCommand(FakeConnection connection) : DbCommand
    {
        private readonly FakeParameterCollection _parameters = new();

        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }

        protected override DbParameterCollection DbParameterCollection => _parameters;

        public override int ExecuteNonQuery() => 0;

        public override object ExecuteScalar() => 0;

        public override void Cancel() { }
        public override void Prepare() { }

        protected override DbParameter CreateDbParameter()
        {
            return new FakeParameter();
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
            => throw new NotSupportedException();
    }

    private sealed class FakeParameter : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        public override string ParameterName { get; set; } = "";
        public override int Size { get; set; }
        public override string SourceColumn { get; set; } = "";
        public override bool SourceColumnNullMapping { get; set; }
        public override object Value { get; set; } = DBNull.Value;

        public override void ResetDbType() { }
    }

    private sealed class FakeParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];

        public override int Count => _items.Count;
        public override object SyncRoot => _items;

        public override int Add(object value)
        {
            _items.Add((DbParameter)value);
            return _items.Count - 1;
        }

        public override void AddRange(Array values) { }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => _items.Any(p => p.ParameterName == value);
        public override void CopyTo(Array array, int index) { }
        public override System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName)
            => _items.RemoveAll(p => p.ParameterName == parameterName);

        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName)
            => _items.First(p => p.ParameterName == parameterName);
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value)
        {
            var index = _items.FindIndex(p => p.ParameterName == parameterName);
            _items[index] = value;
        }
    }
}
