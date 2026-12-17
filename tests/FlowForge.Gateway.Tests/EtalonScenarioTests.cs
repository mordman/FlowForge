using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Blocks.Std;
using FlowForge.Examples;
using FlowForge.GraphEngine;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace FlowForge.Gateway.Tests;

/// <summary>
/// Гейт M1 (§18.16): три эталонных сценария исполняются движком e2e на реальных блоках
/// L2 с мок-портами внешних систем (HTTP/SMTP/файлы in-memory). DSL — schemas/examples.
/// </summary>
public sealed class EtalonScenarioTests
{
    // ── мок-порты внешнего мира ──────────────────────────────────────────
    private sealed class MemoryFileStorage : IFileStorage
    {
        public readonly Dictionary<string, string> Files = new(StringComparer.Ordinal);
        public string Root => "/";

        public Task<Stream> ReadAsync(string path, CancellationToken ct)
            => Files.TryGetValue(path, out var text)
                ? Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
                : throw new FileNotFoundException(path);

        public Task WriteAsync(string path, Stream content, CancellationToken ct)
        {
            using var reader = new StreamReader(content);
            Files[path] = reader.ReadToEnd();
            return Task.CompletedTask;
        }

        public Task CopyAsync(string from, string to, CancellationToken ct) { Files[to] = Files[from]; return Task.CompletedTask; }
        public Task DeleteAsync(string path, CancellationToken ct) { Files.Remove(path); return Task.CompletedTask; }
        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(Files.ContainsKey(path));
        public Task AppendAsync(string path, Stream content, CancellationToken ct) => WriteAsync(path, content, ct);
        public Task MoveAsync(string fromPath, string toPath, CancellationToken ct) => CopyAsync(fromPath, toPath, ct);
        public Task<FileEntry?> InfoAsync(string path, CancellationToken ct) => Task.FromResult<FileEntry?>(null);
        public Task CreateFolderAsync(string path, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteFolderAsync(string path, bool recursive, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<FileEntry>> ListAsync(string folder, string? mask, bool recursive, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<FileEntry>>([]);
    }

    private sealed class RecordingHttp : FlowForge.Blocks.IHttpClientFactory
    {
        public readonly List<string> Requests = [];
        private readonly HttpClient _client;

        public RecordingHttp()
        {
            _client = new HttpClient(new OkHandler(this)) { BaseAddress = new Uri("https://unit.test") };
        }

        private sealed class OkHandler(RecordingHttp owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                owner.Requests.Add(request.RequestUri?.ToString() ?? "?");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"ok":true,"result":{"message_id":42}}""", Encoding.UTF8, "application/json"),
                });
            }
        }

        public HttpClient CreateClient(string name) => _client;
    }

    private sealed class RecordingSmtp : ISmtpClient
    {
        public readonly List<SmtpDelivery> Deliveries = [];
        public Task SendAsync(SmtpDelivery delivery, CancellationToken ct)
        {
            Deliveries.Add(delivery);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAudit : IAuditSink
    {
        public readonly List<AuditEntry> Entries = [];
        public Task AuditAsync(AuditEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class StubCredentials : FlowForge.Blocks.ICredentialResolver
    {
        public Task<ResolvedCredential> ResolveAsync(string credentialRef, CancellationToken ct)
            => credentialRef switch
            {
                "cred://smtp" => Task.FromResult(new ResolvedCredential(credentialRef, "smtp",
                    new Dictionary<string, string>
                    {
                        ["host"] = "smtp.test", ["port"] = "587", ["userName"] = "ops",
                        ["password"] = "p", ["from"] = "flow@test",
                    })),
                "cred://telegram-bot" => Task.FromResult(new ResolvedCredential(credentialRef, "httpApiKey",
                    new Dictionary<string, string> { ["botToken"] = "TEST-TOKEN", ["chatId"] = "-1001234567890" })),
                _ => throw new KeyNotFoundException(credentialRef),
            };
    }

    private sealed class Harness
    {
        public required RunExecutor Executor { get; init; }
        public required MemoryFileStorage Files { get; init; }
        public required RecordingHttp Http { get; init; }
        public required RecordingSmtp Smtp { get; init; }
        public required RecordingAudit Audit { get; init; }
        public required ServiceProvider Provider { get; init; }
    }

    private static Harness BuildHarness()
    {
        var files = new MemoryFileStorage();
        var http = new RecordingHttp();
        var smtp = new RecordingSmtp();
        var audit = new RecordingAudit();
        var services = new ServiceCollection();
        services.AddSingleton<FlowForge.Blocks.ICredentialResolver, StubCredentials>();
        services.AddSingleton<FlowForge.Blocks.IHttpClientFactory>(http);
        services.AddSingleton<FlowForge.Blocks.IFileStorage>(files);
        services.AddSingleton<ISmtpClient>(smtp);
        services.AddSingleton<IAuditSink>(audit);
        services.AddSingleton<FlowForge.Blocks.IBinaryStore>(new ThrowingBinary());
        services.AddSingleton<FlowForge.Blocks.IDbProviderFactory>(new ThrowingDb());
        services.AddBlockPipeline(p => { });
        services.AddStandardBlocks();
        services.AddSingleton<IBlock>(new InnValidatorBlock());
        services.AddBlockRegistry();
        var provider = services.BuildServiceProvider();
        var executor = new RunExecutor(
            provider.GetRequiredService<BlockRegistry>(),
            provider.GetRequiredService<BlockPipeline>(),
            provider,
            new InMemoryRunStore(),
            new DevNullCheckpointStore(),
            new InMemoryWorkflowRepository());
        return new Harness { Executor = executor, Files = files, Http = http, Smtp = smtp, Audit = audit, Provider = provider };
    }

    private sealed class ThrowingBinary : FlowForge.Blocks.IBinaryStore
    {
        public Task<string> PutAsync(Stream s, string? t, CancellationToken ct) => throw new InvalidOperationException();
        public Task<Stream> GetAsync(string r, CancellationToken ct) => throw new InvalidOperationException();
        public Task DeleteAsync(string r, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ThrowingDb : FlowForge.Blocks.IDbProviderFactory
    {
        public System.Data.Common.DbConnection Create(string p, string c) => throw new InvalidOperationException();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "FlowForge.sln")))
            dir = dir.Parent!;
        return dir!.FullName;
    }

    private static WorkflowDefinition LoadEtalon(string file)
        => WorkflowDefinition.Parse(JsonNode.Parse(File.ReadAllText(Path.Combine(
            RepoRoot(), "schemas", "examples", file)))!.AsObject());

    // ── эталон (а): ежедневный ETL счетов ───────────────────────────────

    [Fact]
    public async Task Etalon_a_daily_invoice_etl_executes_end_to_end()
    {
        var harness = BuildHarness();
        var workflow = LoadEtalon("01-etl-invoice-daily.workflow.json");

        harness.Files.Files["/in/etl.csv"] = string.Join('\n',
            "amount;lines;id",
            "100;[2,1];inv-1",
            "-50;[7];inv-2",
            "200;[5];inv-3");

        var state = await harness.Executor.ExecuteAsync(workflow, new RunOptions(
            Params: new Dictionary<string, object?>
            {
                ["sourcePath"] = "/in/etl.csv",
                ["targetPath"] = "/out/clean.csv",
            }));

        Assert.True(state.Status == RunStatus.Succeeded,
            "статус: " + state.Status + "; " + string.Join("; ",
                state.NodeStates.Values.Select(n => $"{n.NodeId}={n.Status}:{n.Error}")));

        // filter отбросил inv-2 (amount=-50); split разложил 2+1 строк; write сохранил 3
        Assert.True(harness.Files.Files.TryGetValue("/out/clean.csv", out var csv));
        Assert.Equal(3, (int)state.Node("write").Outputs["main"][0]["rows"]!);
        Assert.DoesNotContain("inv-2", csv);

        // telegram отправлен (мок HTTP), текст собран из $('write') и $vars
        var telegram = Assert.Single(harness.Http.Requests);
        Assert.Contains("TEST-TOKEN/sendMessage", telegram);
    }

    // ── эталон (б): обработчик ошибок ───────────────────────────────────

    [Fact]
    public async Task Etalon_b_error_handler_executes_end_to_end()
    {
        var harness = BuildHarness();
        var workflow = LoadEtalon("02-error-handler.workflow.json");

        var state = await harness.Executor.ExecuteAsync(workflow, new RunOptions(
            Params: new Dictionary<string, object?> { ["opsEmail"] = "ops@test" },
            Trigger: new JsonObject
            {
                ["workflow"] = new JsonObject { ["name"] = "Ежедневный ETL" },
                ["error"] = new JsonObject { ["code"] = "ETL_FAILED", ["message"] = "csv битый" },
                ["runId"] = "run-x",
                ["blockId"] = "read",
                ["blockType"] = "ETL.ReadCsv",
                ["attempt"] = 2,
            }));

        Assert.True(state.Status == RunStatus.Succeeded,
            string.Join("; ", state.NodeStates.Values.Select(n => $"{n.NodeId}={n.Status}:{n.Error}")));

        var mail = Assert.Single(harness.Smtp.Deliveries);
        Assert.Equal("ops@test", mail.To.Single());
        Assert.Contains("Ежедневный ETL", mail.Subject);   // $('errin').item.json.workflow.name
        var body = mail.TextBody ?? mail.HtmlBody ?? "";
        Assert.Contains("ETL_FAILED", body);
        Assert.Contains("run-x", body);
        Assert.Contains("read (ETL.ReadCsv)", body);

        var audit = Assert.Single(harness.Audit.Entries);
        Assert.Equal("run.failed", audit.Action);
        var auditOut = state.Node("audit").Outputs["main"].First(o => o.ContainsKey("target"));
        Assert.Equal("run-x", (string)auditOut["target"]!);   // target из $('errin') → item-выход
    }

    // ── эталон (в): кастомный блок (гейт: custom block) ─────────────────

    [Fact]
    public async Task Etalon_c_custom_inn_validator_gate_executes_end_to_end()
    {
        var harness = BuildHarness();
        var workflow = LoadEtalon("03-inn-gate.workflow.json");

        // 7707083893 — валидный ИНН (юрлицо, контрольная сумма); 1234567890 — нет
        harness.Files.Files["/in/suppliers.csv"] = string.Join('\n',
            "inn;name",
            "7707083893;ООО Ромашка",
            "1234567890;ИП Иванов",
            "7830002293;ООО Лютик");

        var state = await harness.Executor.ExecuteAsync(workflow, new RunOptions(
            Params: new Dictionary<string, object?>
            {
                ["sourcePath"] = "/in/suppliers.csv",
                ["validPath"] = "/out/valid.csv",
            }));

        Assert.True(state.Status == RunStatus.Succeeded,
            string.Join("; ", state.NodeStates.Values.Select(n => $"{n.NodeId}={n.Status}:{n.Error}")));

        Assert.True(harness.Files.Files.TryGetValue("/out/valid.csv", out var csv));
        Assert.Contains("7707083893", csv);
        Assert.Contains("7830002293", csv);
        Assert.DoesNotContain("1234567890", csv);
        Assert.Equal(2, (int)state.Node("valid").Outputs["main"][0]["rows"]!);   // валидные
        Assert.Equal(NodeStatus.Succeeded, state.Node("reject").Status);          // отклонённые → лог
    }
}
