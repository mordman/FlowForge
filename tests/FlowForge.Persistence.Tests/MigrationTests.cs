using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlowForge.Blocks;
using FlowForge.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FlowForge.Persistence.Tests;

/// <summary>
/// DB-15 (§4.14, очередь «Осталось» из follow-ups-2026-12-28.md): миграционные
/// SQL-скрипты для существующих прод-БД (EnsureCreated новые таблицы не добавляет).
/// 002_m7_rbac_forms_pg.sql: тела таблиц дрифт-гвардятся против артефакта
/// 001_initial_pg.sql (транзитивно — против модели); семантика — восстановление
/// db-режима стор после применения инкремента к «легаси»-схеме без двух таблиц.
/// </summary>
public sealed class MigrationTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"ff-mig-{Guid.NewGuid():N}.db");
    private readonly SqliteConnection _connection;

    public MigrationTests()
    {
        _connection = new SqliteConnection($"Data Source={_dbPath}");
        _connection.Open();
        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        File.Delete(_dbPath);
    }

    private FlowForgeDbContext CreateContext()
        => new(new DbContextOptionsBuilder<FlowForgeDbContext>()
            .UseSqlite(_connection)
            .Options);

    private DbContextOptions<FlowForgeDbContext> Options
        => new DbContextOptionsBuilder<FlowForgeDbContext>().UseSqlite(_connection).Options;

    private static string MigrationsDir
        => Path.Combine(RepoRoot, "src", "infra", "FlowForge.Persistence", "Migrations");

    // ── дрифт-гвард: 002 против артефакта 001 (транзитивно — против модели) ──────────

    [Fact]
    public void Migration_002_pg_matches_artifact_and_is_idempotent()
    {
        var initial = File.ReadAllText(Path.Combine(MigrationsDir, "001_initial_pg.sql"));
        var incremental = File.ReadAllText(Path.Combine(MigrationsDir, "002_m7_rbac_forms_pg.sql"));

        // покрытие — ровно две таблицы, которых нет в БД до M7/до follow-up D
        // (EnsureCreated в существующую базу их не добавит; остальные 18 — с M1)
        var created = new List<string>();
        foreach (Match match in Regex.Matches(incremental, @"CREATE TABLE IF NOT EXISTS\s+([a-z_]+)"))
            created.Add(match.Groups[1].Value);
        created.Sort(StringComparer.Ordinal);
        Assert.Equal(new[] { "form_tickets", "role_access" }, created);

        // тела таблиц байт-в-байт из дрифт-гвардимого артефакта 001 (→ транзитивно из модели)
        Assert.Equal(TableBody(initial, "role_access"), TableBody(incremental, "role_access"));
        Assert.Equal(TableBody(initial, "form_tickets"), TableBody(incremental, "form_tickets"));

        // идемпотентность: незащищённых DDL нет; оба индекса — под IF NOT EXISTS
        Assert.Empty(Regex.Matches(incremental, @"CREATE TABLE (?!IF NOT EXISTS)"));
        Assert.Empty(Regex.Matches(incremental, @"CREATE INDEX (?!IF NOT EXISTS)"));
        Assert.Equal(2, Regex.Matches(incremental, @"CREATE INDEX IF NOT EXISTS ""IX_form_tickets_").Count);
    }

    // ── B4-полный (аудит 2026-12-29): 003 — outbox-payload журнала эффектов ──────

    [Fact]
    public async Task Migration_003_pg_adds_effect_journal_resultjson()
    {
        var incremental = File.ReadAllText(Path.Combine(MigrationsDir, "003_effect_journal_result_pg.sql"));

        // идемпотентная форма для PG; ничего, кроме колонки, не трогает
        Assert.Contains("ALTER TABLE effect_journal ADD COLUMN IF NOT EXISTS \"ResultJson\" text;", incremental);
        Assert.Empty(Regex.Matches(incremental, @"CREATE TABLE|CREATE INDEX|DROP |UPDATE |DELETE "));

        // «прод до B4-полного»: колонки нет — журнал нефункционален под новой сборкой
        // (EF пишет все маппинг-колонки, включая ResultJson) → 003 обязан применяться ДО обновления платформы
        using (var db = CreateContext())
            db.Database.ExecuteSqlRaw("ALTER TABLE effect_journal DROP COLUMN \"ResultJson\"");
        var journal = new DbEffectJournal(Options);
        await Assert.ThrowsAnyAsync<Exception>(() => journal.WriteIntentAsync(new EffectIntent(
            "run-003", "n1", "NET.HttpRequest", "t1", "run-003:n1", "миграция 003")));

        // SQLite-эквивалент 003 (ADD COLUMN IF NOT EXISTS — синтаксис PG; SQLite — ADD COLUMN)
        using (var db = CreateContext())
            db.Database.ExecuteSqlRaw("ALTER TABLE effect_journal ADD COLUMN \"ResultJson\" text");

        // после инкремента: журнал пишется, outbox-payload — туда и обратно (roundtrip reconcile)
        var intentId = await journal.WriteIntentAsync(new EffectIntent(
            "run-003", "n1", "NET.HttpRequest", "t1", "run-003:n1", "миграция 003"));
        var result = new BlockResult(
            new Dictionary<string, List<Item>>
            {
                ["main"] = [new Item(new JsonObject { ["ok"] = true })],
            },
            BlockOutcome.Ok, "ext-1");
        await journal.CompleteWithResultAsync(intentId, result.ExternalId, BlockResultJson.Serialize(result));

        var records = await journal.GetByRunAsync("run-003");
        var record = Assert.Single(records);
        Assert.Equal("completed", record.Status);
        Assert.Equal("n1", record.BlockId);
        Assert.Equal("ext-1", record.ExternalId);
        Assert.NotNull(record.ResultJson);
        var restored = BlockResultJson.DeserializePorts(record.ResultJson!);
        Assert.True((bool)restored["main"][0]["ok"]!);
    }

    // ── семантика: инкремент восстанавливает db-режим на «легаси»-схеме (ADR-0009) ───

    [Fact]
    public async Task Incremental_ddl_restores_legacy_schema_to_db_mode()
    {
        // «прод до M7»: обеих таблиц нет — персистенс деградирует (fallback, ADR-0009)
        using (var db = CreateContext())
        {
            db.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS role_access");
            db.Database.ExecuteSqlRaw("DROP TABLE IF EXISTS form_tickets");
        }
        var legacyForms = new DbFormTicketStore(Options, "t1", "secret-1");
        await legacyForms.IssueAsync(Ticket("tok-legacy"));
        Assert.Equal("fallback", legacyForms.StorageMode);

        // инкрементальный DDL (SQLite-эквивалент 002_m7_rbac_forms_pg.sql), дважды — идемпотентно
        using (var db = CreateContext())
        {
            db.Database.ExecuteSqlRaw(RoleAccessSqliteDdl);
            db.Database.ExecuteSqlRaw(FormTicketsSqliteDdl);
            db.Database.ExecuteSqlRaw(RoleAccessSqliteDdl);
            db.Database.ExecuteSqlRaw(FormTicketsSqliteDdl);
        }

        // persist восстановлен: тикеты — из БД; role_access — CRUD через EF (сид §13 — Gateway на старте)
        var forms = new DbFormTicketStore(Options, "t1", "secret-1");
        var ticket = await forms.IssueAsync(Ticket("tok-recovered"));
        Assert.Equal("db", forms.StorageMode);
        var reloaded = await forms.GetAsync(ticket.Token);
        Assert.NotNull(reloaded);
        Assert.Equal("Заявка", reloaded!.Title);

        using (var db = CreateContext())
        {
            db.RoleAccess.Add(new RoleAccessEntity
            {
                TenantId = "t1",
                Role = "editor",
                PolicyJson = """{"allowAllBlocks":true}""",
                UpdatedBy = "migration",
                UpdatedAt = DateTime.UtcNow,
            });
            db.SaveChanges();
            Assert.Equal("editor", db.RoleAccess.AsNoTracking().Single().Role);
        }
    }

    private static FormTicket Ticket(string token, DateTimeOffset? expiresAt = null) => new(
        token, "", "wf-f", "run-x", "n", "form:n", "form", "Заявка",
        [new FormField("email", "E-mail", "email", true)],
        [], 1, [], false, expiresAt ?? DateTimeOffset.UtcNow.AddHours(24));

    private static string TableBody(string script, string table)
    {
        var match = Regex.Match(
            script, @"CREATE TABLE\s+(?:IF NOT EXISTS\s+)?" + table + @"\s*\(([\s\S]*?)\);");
        Assert.True(match.Success, $"DDL таблицы {table} не найден");
        return match.Groups[1].Value.Replace("\r", "");
    }

    // SQLite-эквивалент 002_m7_rbac_forms_pg.sql (прод-скрипт — PostgreSQL; семантика
    // восстановления доказывается на SQLite-провайдере без живого PG)
    private const string RoleAccessSqliteDdl = """
        CREATE TABLE IF NOT EXISTS role_access (
            "TenantId" TEXT NOT NULL,
            "Role" TEXT NOT NULL,
            "PolicyJson" TEXT NOT NULL,
            "UpdatedBy" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL,
            CONSTRAINT "PK_role_access" PRIMARY KEY ("TenantId", "Role")
        );
        """;

    private const string FormTicketsSqliteDdl = """
        CREATE TABLE IF NOT EXISTS form_tickets (
            "Token" TEXT NOT NULL,
            "TenantId" TEXT NOT NULL,
            "WorkflowId" TEXT NOT NULL,
            "RunId" TEXT NULL,
            "NodeId" TEXT NOT NULL,
            "EventKey" TEXT NOT NULL,
            "Kind" TEXT NOT NULL,
            "Title" TEXT NOT NULL,
            "FieldsJson" TEXT NOT NULL,
            "OptionsJson" TEXT NOT NULL,
            "Quorum" INTEGER NOT NULL,
            "DecisionsJson" TEXT NOT NULL,
            "Used" INTEGER NOT NULL,
            "ExpiresAt" TEXT NOT NULL,
            "IssuedAt" TEXT NOT NULL,
            CONSTRAINT "PK_form_tickets" PRIMARY KEY ("Token")
        );
        CREATE INDEX IF NOT EXISTS "IX_form_tickets_ExpiresAt" ON "form_tickets" ("ExpiresAt");
        CREATE INDEX IF NOT EXISTS "IX_form_tickets_RunId" ON "form_tickets" ("RunId");
        """;

    private static string RepoRoot =>
        FindRepoRoot(AppContext.BaseDirectory);

    private static string FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "FlowForge.sln")))
                return dir.FullName;
            dir = dir.Parent!;
        }

        return ".";
    }
}
