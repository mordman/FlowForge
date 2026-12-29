using Cronos;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FlowForge.Gateway;

/// <summary>
/// Scheduler TIM-01: тик ≤ 1 c → активация due-расписаний (p95 ≤ 5 с ТЗ §1),
/// misfire catchUpOne/fireAndProceed/skip, overlap skip/queue/allow (§4.21).
/// Cron — Cronos (MIT). Активные расписания — таблица schedules.
/// </summary>
public sealed class SchedulerHostedService(
    IServiceProvider services,
    ILogger<SchedulerHostedService> logger) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Scheduler запущен: тик {Tick}", Tick);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "тик шедулера упал; следующий через {Tick}", Tick);
            }

            await Task.Delay(Tick, stoppingToken);
        }
    }

    private async Task TickOnceAsync(CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<FlowForgeDbContext>>();
        var executor = scope.ServiceProvider.GetRequiredService<RunExecutor>();
        await using var db = new FlowForgeDbContext(options);

        var due = await db.Schedules.Where(s => s.IsActive).ToListAsync(ct);
        foreach (var schedule in due)
        {
            var (fire, next) = ShouldFire(schedule, DateTimeOffset.UtcNow);
            schedule.NextFireAt = next?.UtcDateTime;
            if (!fire)
                continue;

            if (await OverlapBlocksAsync(db, schedule, ct))
            {
                logger.LogInformation("расписание {Id}: overlap=skip (run уже активен)", schedule.Id);
                continue;
            }

            var definition = await LoadWorkflowAsync(scope, schedule.WorkflowId);
            if (definition is null)
            {
                logger.LogWarning("расписание {Id}: сценарий {Wf} не найден", schedule.Id, schedule.WorkflowId);
                continue;
            }

            schedule.LastFireAt = DateTime.UtcNow;
            logger.LogInformation("расписание {Id} → запуск {Wf} (cron {Cron})", schedule.Id, schedule.WorkflowId, schedule.Cron);
            await executor.ExecuteAsync(definition, new RunOptions(
                TenantId: schedule.TenantId,
                Trigger: new System.Text.Json.Nodes.JsonObject
                {
                    ["scheduled"] = true,
                    ["scheduleId"] = schedule.Id,
                    ["cron"] = schedule.Cron,
                    ["at"] = DateTimeOffset.UtcNow.ToString("O"),
                }), ct);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Математика активации: (запускать сейчас?, следующий NextFire).</summary>
    public static (bool Fire, DateTimeOffset? Next) ShouldFire(ScheduleEntity schedule, DateTimeOffset now)
    {
        var expr = CronExpression.Parse(Normalize(schedule.Cron));

        // S8 (аудит 2026-12-29): расписание считается в СВОЁМ часовом поясе (schedule.Timezone,
        // IANA), а не в TimeZoneInfo.Local хоста — расписание «по Москве» и одинаково при
        // любом TZ сервера. Неверный IANA-идентификатор — явная ошибка, а не тихий сдвиг.
        var tz = ResolveTimeZone(schedule.Timezone);

        // первый расчёт
        if (schedule.NextFireAt is null)
            return (false, expr.GetNextOccurrence(now - TimeSpan.FromMinutes(1), tz));

        var next = new DateTimeOffset(schedule.NextFireAt.Value, TimeSpan.Zero);
        if (now < next)
            return (false, next);

        var following = expr.GetNextOccurrence(now, tz);
        return schedule.Misfire switch
        {
            "skip" => (false, following),                                  // пропущенное теряем
            "fireAndProceed" => (true, following),                         // одно срабатывание
            _ => (true, following),                                        // catchUpOne (умолчание)
        };
    }

    private static TimeZoneInfo ResolveTimeZone(string? iana)
    {
        try
        {
            return string.IsNullOrWhiteSpace(iana) ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(iana);
        }
        catch (TimeZoneNotFoundException)
        {
            throw new InvalidOperationException(
                $"расписание: неизвестный часовой пояс «{iana}» (IANA-идентификатор, напр. Europe/Moscow)");
        }
    }

    /// <summary>Cronos: 5 полей (мин час день месяц день-недели).</summary>
    public static string Normalize(string cron)
    {
        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 6 ? string.Join(" ", parts.Take(5)) : cron;
    }

    private static async Task<bool> OverlapBlocksAsync(FlowForgeDbContext db, ScheduleEntity schedule, CancellationToken ct)
    {
        if (schedule.Overlap == "allow")
            return false;
        var active = await db.Runs.AnyAsync(
            r => r.WorkflowId == schedule.WorkflowId
                && (r.Status == "Running" || r.Status == "Pending" || r.Status == "Paused"),
            ct);
        return active && schedule.Overlap == "skip";
    }

    private static async Task<WorkflowDefinition?> LoadWorkflowAsync(IServiceScope scope, string workflowId)
    {
        var repo = scope.ServiceProvider.GetRequiredService<IWorkflowRepository>();
        return await repo.GetAsync(workflowId);
    }
}
