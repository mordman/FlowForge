using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Persistence;

/// <summary>
/// EF-модель FlowForge — 20 таблиц (§9 durable/§14 API): тенанты, пользователи, проекты,
/// сценарии и версии, запуски + события + результаты блоков + буферы, чекпойнты, идемпотентность,
/// журнал эффектов, креды (AES-GCM), binary-рефы, маршруты вебхуков, расписания, переменные,
/// теги, аудит-лог, политики RBAC (M7 §13: роль → доступы к блокам), тикеты форм/согласований
/// (M6 §4.16, ADR-0009: single-use карточки переживают рестарт Gateway).
/// JSON — в TEXT-колонках; байты в БД не хранятся (§1.3 — только ссылки).
/// Имена таблиц snake_case; изоляция тенантов — TenantId в каждой строке + индексы.
/// </summary>
public sealed class FlowForgeDbContext(DbContextOptions<FlowForgeDbContext> options)
    : DbContext(options)
{
    public DbSet<TenantEntity> Tenants => Set<TenantEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<ProjectEntity> Projects => Set<ProjectEntity>();
    public DbSet<WorkflowEntity> Workflows => Set<WorkflowEntity>();
    public DbSet<WorkflowVersionEntity> WorkflowVersions => Set<WorkflowVersionEntity>();
    public DbSet<RunEntity> Runs => Set<RunEntity>();
    public DbSet<RunEventEntity> RunEvents => Set<RunEventEntity>();
    public DbSet<BlockResultEntity> BlockResults => Set<BlockResultEntity>();
    public DbSet<CheckpointEntity> Checkpoints => Set<CheckpointEntity>();
    public DbSet<IdempotencyEntity> Idempotency => Set<IdempotencyEntity>();
    public DbSet<EffectJournalEntity> EffectJournal => Set<EffectJournalEntity>();
    public DbSet<CredentialEntity> Credentials => Set<CredentialEntity>();
    public DbSet<BinaryEntity> Binaries => Set<BinaryEntity>();
    public DbSet<WebhookRouteEntity> WebhookRoutes => Set<WebhookRouteEntity>();
    public DbSet<ScheduleEntity> Schedules => Set<ScheduleEntity>();
    public DbSet<VariableEntity> Variables => Set<VariableEntity>();
    public DbSet<TagEntity> Tags => Set<TagEntity>();
    public DbSet<AuditLogEntity> AuditLog => Set<AuditLogEntity>();
    public DbSet<RoleAccessEntity> RoleAccess => Set<RoleAccessEntity>();
    public DbSet<FormTicketEntity> FormTickets => Set<FormTicketEntity>();

    /// <summary>Число таблиц схемы — инвариант drift-guard.</summary>
    public const int TableCount = 20;

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<TenantEntity>(e =>
        {
            e.ToTable("tenants");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
        });
        b.Entity<UserEntity>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.Login }).IsUnique();
        });
        b.Entity<ProjectEntity>(e =>
        {
            e.ToTable("projects");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TenantId);
        });
        b.Entity<WorkflowEntity>(e =>
        {
            e.ToTable("workflows");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TenantId);
        });
        b.Entity<WorkflowVersionEntity>(e =>
        {
            e.ToTable("workflow_versions");
            e.HasKey(x => new { x.WorkflowId, x.Version });
            e.HasIndex(x => x.TenantId);
        });
        b.Entity<RunEntity>(e =>
        {
            e.ToTable("runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.WorkflowId });
            e.HasIndex(x => x.Status);
        });
        b.Entity<RunEventEntity>(e =>
        {
            e.ToTable("run_events");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RunId);
        });
        b.Entity<BlockResultEntity>(e =>
        {
            e.ToTable("block_results");
            e.HasKey(x => new { x.RunId, x.NodeId });
            e.HasIndex(x => x.RunId);
        });
        b.Entity<CheckpointEntity>(e =>
        {
            e.ToTable("checkpoints");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RunId);
        });
        b.Entity<IdempotencyEntity>(e =>
        {
            e.ToTable("idempotency_records");
            e.HasKey(x => x.Key);
            e.HasIndex(x => x.ExpiresAt);
        });
        b.Entity<EffectJournalEntity>(e =>
        {
            e.ToTable("effect_journal");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RunId);
        });
        b.Entity<CredentialEntity>(e =>
        {
            e.ToTable("credentials");
            e.HasKey(x => new { x.TenantId, x.Id });
        });
        b.Entity<BinaryEntity>(e =>
        {
            e.ToTable("binaries");
            e.HasKey(x => x.Reference);
            e.HasIndex(x => x.TenantId);
        });
        b.Entity<WebhookRouteEntity>(e =>
        {
            e.ToTable("webhook_routes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.Path, x.Method }).IsUnique();
        });
        b.Entity<ScheduleEntity>(e =>
        {
            e.ToTable("schedules");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TenantId);
        });
        b.Entity<VariableEntity>(e =>
        {
            e.ToTable("variables");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.Scope, x.Name }).IsUnique();
        });
        b.Entity<TagEntity>(e =>
        {
            e.ToTable("tags");
            e.HasKey(x => new { x.TenantId, x.Name });
        });
        b.Entity<AuditLogEntity>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.At });
        });
        b.Entity<RoleAccessEntity>(e =>
        {
            // M7 (§13): политика доступа роли к блокам — JSON в TEXT-колонке
            e.ToTable("role_access");
            e.HasKey(x => new { x.TenantId, x.Role });
            e.Property(x => x.Role).HasMaxLength(64);
            e.Property(x => x.PolicyJson).HasMaxLength(65536);
        });
        b.Entity<FormTicketEntity>(e =>
        {
            // M6 (§4.16, ADR-0009): тикеты форм/согласований — persist (single-use,
            // quorum-решения в строке); зачистка истёкших — по индексу ExpiresAt
            e.ToTable("form_tickets");
            e.HasKey(x => x.Token);
            e.Property(x => x.Token).HasMaxLength(64);
            e.HasIndex(x => x.RunId);
            e.HasIndex(x => x.ExpiresAt);
        });
    }
}

public sealed class TenantEntity
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class UserEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Login { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class ProjectEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class WorkflowEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string CurrentVersion { get; set; } = "1.0.0";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class WorkflowVersionEntity
{
    public string WorkflowId { get; set; } = "";
    public string Version { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string DefinitionJson { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class RunEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string WorkflowVersion { get; set; } = "1.0.0";
    public string WorkflowName { get; set; } = "";
    public string UserId { get; set; } = "";
    public string? CorrelationId { get; set; }
    public string Status { get; set; } = "";
    public string? Error { get; set; }
    public string? WaitingNode { get; set; }
    public string? WaitingEventKey { get; set; }
    public string ParamsJson { get; set; } = "{}";
    public string BuffersJson { get; set; } = "{}";
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public sealed class RunEventEntity
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string TenantId { get; set; } = "";
    public DateTime At { get; set; }
    public string Type { get; set; } = "";
    public string? NodeId { get; set; }
    public string Message { get; set; } = "";
}

public sealed class BlockResultEntity
{
    public string RunId { get; set; } = "";
    public string NodeId { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Status { get; set; } = "";
    public int Attempt { get; set; }
    public string OutputsJson { get; set; } = "{}";
    public string BinaryRefsJson { get; set; } = "[]";
    public string? Error { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public sealed class CheckpointEntity
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public string BlockType { get; set; } = "";
    public int Attempt { get; set; }
    public string ResultRef { get; set; } = "";
    public DateTime SavedAt { get; set; }
}

public sealed class IdempotencyEntity
{
    public string Key { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Status { get; set; } = "";
    public string? ResultJson { get; set; }
    public string? ExternalId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public sealed class EffectJournalEntity
{
    public string Id { get; set; } = "";
    public string RunId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public string BlockType { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "pending";
    public string? ExternalId { get; set; }
    public string? ErrorCode { get; set; }
    /// <summary>B4-полный (аудит 2026-12-29): outbox-payload — сериализованный BlockResult
    /// (BlockResultJson), для reconcile прерванных узлов при resume.</summary>
    public string? ResultJson { get; set; }
    public DateTime WrittenAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public sealed class CredentialEntity
{
    public string TenantId { get; set; } = "";
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string CipherBase64 { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

public sealed class BinaryEntity
{
    public string Reference { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string StoragePath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class WebhookRouteEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Method { get; set; } = "POST";
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}

public sealed class ScheduleEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string Cron { get; set; } = "";
    public string Timezone { get; set; } = "Europe/Moscow";
    public string Misfire { get; set; } = "catchUpOne";
    public string Overlap { get; set; } = "skip";
    public bool IsActive { get; set; } = true;
    public DateTime? LastFireAt { get; set; }
    public DateTime? NextFireAt { get; set; }
}

public sealed class VariableEntity
{
    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string Scope { get; set; } = "project";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

public sealed class TagEntity
{
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#2563eb";
}

public sealed class AuditLogEntity
{
    public long Id { get; set; }
    public string TenantId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public string BlockType { get; set; } = "";
    public string Action { get; set; } = "";
    public string Actor { get; set; } = "";
    public string? ErrorCode { get; set; }
    public DateTime At { get; set; }
}

/// <summary>
/// M7 (§13): политика доступа роли к блокам платформы. TenantId+Role — ключ;
/// PolicyJson — сериализованная RoleAccessPolicy (allowAll/allowedGroups/allowedBlocks/
/// deniedBlocks/каналы). Управление — Admin Panel (admin/) и /api/v1/admin/roles.
/// </summary>
public sealed class RoleAccessEntity
{
    public string TenantId { get; set; } = "";
    public string Role { get; set; } = "";
    public string PolicyJson { get; set; } = "{}";
    public string UpdatedBy { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// M6 (§4.16, ADR-0009): тикет формы/согласования — single-use подписанный токен (persist:
/// рестарт Gateway не теряет открытые карточки). Подпись не хранится (пересчитывается из
/// секрета при чтении); FieldsJson/OptionsJson/DecisionsJson — JSON в TEXT; Used — consume;
/// ExpiresAt — TTL 24 ч (зачистка по индексу), RunId — поиск карточки движком (FindAsync).
/// </summary>
public sealed class FormTicketEntity
{
    public string Token { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string? RunId { get; set; }
    public string NodeId { get; set; } = "";
    public string EventKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string FieldsJson { get; set; } = "[]";
    public string OptionsJson { get; set; } = "[]";
    public int Quorum { get; set; }
    public string DecisionsJson { get; set; } = "[]";
    public bool Used { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime IssuedAt { get; set; }
}
