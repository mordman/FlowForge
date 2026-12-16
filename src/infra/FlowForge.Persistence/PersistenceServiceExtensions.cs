using FlowForge.Blocks;
using FlowForge.GraphEngine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Persistence;

/// <summary>Настройки персистентности: провайдер (postgres|sqlite), строка подключения, каталог байтов.</summary>
public sealed class PersistenceOptions
{
    public string Provider { get; set; } = "sqlite";
    public string ConnectionString { get; set; } = "Data Source=flowforge.db";
    public string? BinaryDirectory { get; set; }
    public string DefaultTenantId { get; set; } = "default";
    public string? CredentialsMasterKeyBase64 { get; set; }
}

public static class PersistenceServiceExtensions
{
    /// <summary>
    /// Регистрирует EF-контекст (§9/§14) и PG/SQLite-реализации портов: IRunStore, IWorkflowRepository,
    /// ICheckpointStore, IIdempotencyStore, IEffectJournal, IBinaryStore, IAuditSink (per-tenant).
    /// </summary>
    public static IServiceCollection AddFlowForgePersistence(
        this IServiceCollection services,
        Action<PersistenceOptions>? configure = null)
    {
        var options = new PersistenceOptions();
        configure?.Invoke(options);

        // Options — singleton: синглтон-сторы потребляют DbContextOptions напрямую;
        // сам контекст — scoped (короткие операции с EnsureCreated/SaveChanges)
        var optionsBuilder = new DbContextOptionsBuilder<FlowForgeDbContext>();
        if (options.Provider == "postgres")
            optionsBuilder.UseNpgsql(options.ConnectionString);
        else
            optionsBuilder.UseSqlite(options.ConnectionString);
        services.TryAddSingleton(optionsBuilder.Options);
        services.TryAddScoped<FlowForgeDbContext>(sp =>
            new(sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>()));
        services.TryAddSingleton(options);
        services.TryAddSingleton<IRunStore, DbRunStore>();
        services.TryAddSingleton<IWorkflowRepository, DbWorkflowRepository>();
        services.TryAddSingleton<ICheckpointStore, DbCheckpointStore>();
        services.TryAddSingleton<IIdempotencyStore, DbIdempotencyStore>();
        services.TryAddSingleton<IEffectJournal, DbEffectJournal>();
        services.TryAddSingleton<IAuditSink, DbAuditSink>();
        services.TryAddSingleton<IBinaryStore>(sp => new DbBinaryStore(
            sp.GetRequiredService<DbContextOptions<FlowForgeDbContext>>(),
            options.DefaultTenantId, options.BinaryDirectory));
        return services;
    }

    /// <summary>Схема БД без живого подключения (drift-guard + DbMigration-блоку §4.14).</summary>
    public static string GenerateCreateScript(string provider = "postgres", string connectionString = "Host=localhost;Database=flowforge")
    {
        var options = provider == "postgres"
            ? new DbContextOptionsBuilder<FlowForgeDbContext>().UseNpgsql(connectionString).Options
            : new DbContextOptionsBuilder<FlowForgeDbContext>().UseSqlite(connectionString).Options;
        using var db = new FlowForgeDbContext(options);
        return db.Database.GenerateCreateScript();
    }
}
