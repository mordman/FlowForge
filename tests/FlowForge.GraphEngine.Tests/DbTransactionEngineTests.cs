using System.Data.Common;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.GraphEngine;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FlowForge.GraphEngine.Tests;

/// <summary>M2.2f — DB.DbTransaction (§4.1): движковый регион с реальным SQLite —
/// commit при успехе, rollback при падении тела.</summary>
public sealed class DbTransactionEngineTests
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
                : throw new NotSupportedException("провайдер не поддерживается: " + provider);
    }

    private sealed class FileCredentialResolver(string connectionString) : ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string reference, CancellationToken ct)
            => reference == "cred://db"
                ? Task.FromResult(new ResolvedCredential(
                    reference, "httpBasic",
                    new Dictionary<string, string> { ["connectionString"] = connectionString }))
                : throw new InvalidOperationException("неизвестный кред " + reference);
    }

    private sealed class NullCheckpointStore : ICheckpointStore
    {
        public Task SaveAsync(BlockCheckpoint checkpoint, CancellationToken ct)
            => Task.CompletedTask;
    }

    private sealed class SqliteHarness
    {
        public RunExecutor Executor { get; }

        public SqliteHarness(TempDb db)
        {
            var services = new ServiceCollection();
            services.AddSingleton<ICredentialResolver>(
                new FileCredentialResolver("Data Source=" + db.Path));
            services.AddSingleton<IDbProviderFactory>(new SqliteProviderFactory());
            services.AddSingleton<IBinaryStore>(new EmptyBinaryStore());
            services.AddSingleton<IHttpClientFactory>(new EmptyHttpFactory());
            services.AddBlockPipeline(p => { });
            services.AddBlockRegistry();
            services.AddSingleton<IBlock>(new SqlExecuteBlock());
            services.AddSingleton<IBlock>(new DbTransactionBlock());
            services.AddSingleton<IBlock>(new StartBlock());
            services.AddSingleton<IBlock>(new NoOpBlock());
            var provider = services.BuildServiceProvider();
            Executor = new RunExecutor(
                provider.GetRequiredService<BlockRegistry>(),
                provider.GetRequiredService<BlockPipeline>(),
                provider,
                new InMemoryRunStore(),
                new NullCheckpointStore(),
                new InMemoryWorkflowRepository());
        }
    }

    private sealed class EmptyBinaryStore : IBinaryStore
    {
        public Task<string> PutAsync(Stream content, string? name, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<Stream> GetAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();
        public Task DeleteAsync(string reference, CancellationToken ct)
            => throw new NotSupportedException();
    }

    private sealed class EmptyHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private static WorkflowDefinition Workflow(string graphJson, string? workflowId = null)
        => WorkflowDefinition.Parse(JsonNode.Parse($$"""
            {
              "schemaVersion": "1.0",
              "metadata": { "id": "{{workflowId ?? "wf-tx"}}", "name": "Тест", "version": "1.0.0" },
              "params": [],
              "vars": [],
              "graph": {{graphJson}}
            }
            """)!.AsObject());

    private static string Nodes(string nodesJson, string edgesJson)
        => $$"""{ "nodes": {{nodesJson}}, "edges": {{edgesJson}} }""";

    [Fact]
    public async Task DbTransaction_commits_region_on_success()
    {
        using var db = new TempDb();
        db.Execute("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        var harness = new SqliteHarness(db);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "tx", "type": "DB.DbTransaction", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db" } },
              { "id": "ins1", "type": "DB.SqlExecute", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "one" } } },
              { "id": "ins2", "type": "DB.SqlExecute", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "two" } } } ]
            """,
            """
            [ { "from": "start", "to": "tx" }, { "from": "tx", "to": "ins1" },
              { "from": "ins1", "to": "ins2" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.True(state.Status == RunStatus.Succeeded, $"run: {state.Error}");
        Assert.Equal(2, db.Count("SELECT COUNT(*) FROM t"));   // commit сохранил оба INSERT
    }

    [Fact]
    public async Task DbTransaction_rolls_back_region_on_failure()
    {
        using var db = new TempDb();
        db.Execute("CREATE TABLE t (id INTEGER PRIMARY KEY, v TEXT)");
        var harness = new SqliteHarness(db);
        var wf = Workflow(Nodes(
            """
            [ { "id": "start", "type": "FLW.Start", "version": "1.0.0" },
              { "id": "tx", "type": "DB.DbTransaction", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db" } },
              { "id": "ins1", "type": "DB.SqlExecute", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO t (v) VALUES (@v)", "parameters": { "v": "one" } } },
              { "id": "broken", "type": "DB.SqlExecute", "version": "1.0.0",
                "config": { "provider": "sqlite", "credential": "cred://db",
                  "sql": "INSERT INTO nowhere (v) VALUES (@v)", "parameters": { "v": "x" } } } ]
            """,
            """
            [ { "from": "start", "to": "tx" }, { "from": "tx", "to": "ins1" },
              { "from": "ins1", "to": "broken" } ]
            """));

        var state = await harness.Executor.ExecuteAsync(wf);

        Assert.True(state.Status == RunStatus.Failed, $"run: {state.Error}");
        Assert.Equal(0, db.Count("SELECT COUNT(*) FROM t"));   // rollback: первый INSERT откачен
        Assert.Contains("транзакция откачена", state.Error);
    }
}
