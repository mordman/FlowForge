using System.Collections.Concurrent;
using FlowForge.Blocks;
using FlowForge.GraphEngine;
using FlowForge.Persistence;
using FlowForge.Storage;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace FlowForge.Gateway;

/// <summary>События Run в нотации §14 SignalR /hubs/runs.</summary>
public interface IRunEventNotifier
{
    Task NotifyAsync(string runId, string type, string? nodeId, string message, CancellationToken ct = default);
}

/// <summary>SignalR-адаптер: группа по runId, события run.*/block.* (§14).</summary>
public sealed class SignalRRunNotifier(IHubContext<RunsHub> hub) : IRunEventNotifier
{
    public async Task NotifyAsync(string runId, string type, string? nodeId, string message, CancellationToken ct = default)
    {
        await hub.Clients.Group(RunsHub.GroupName(runId))
            .SendAsync("run-event", new
            {
                runId,
                type,
                nodeId,
                message,
                at = DateTimeOffset.UtcNow,
            }, ct);
    }
}

/// <summary>
/// Декоратор IRunStore (§9 + §14): при каждом сохранении состояния публикует НОВЫЕ события
/// в /hubs/runs. Имена движка транслируются в нотацию ТЗ: node.started→block.started,
/// node.succeeded/failed/skipped→block.completed, run.*→run.*.
/// </summary>
public sealed class BroadcastingRunStore(
    DbContextOptions<FlowForgeDbContext> options,
    IRunEventNotifier notifier,
    RunCompletionWaiter waiter) : IRunStore
{
    private readonly ConcurrentDictionary<string, int> _published = new(StringComparer.Ordinal);

    public async Task SaveAsync(RunState state, CancellationToken ct = default)
    {
        var inner = new DbRunStore(options);
        await inner.SaveAsync(state, ct);
        waiter.TryComplete(state);   // Follow-up B (M2): событийное завершение ожиданий вебхука lastNode
        var already = _published.GetOrAdd(state.RunId, _ => 0);
        var fresh = state.Events.Skip(already).Take(state.Events.Count - already).ToList();
        if (fresh.Count > 0)
            _published[state.RunId] = state.Events.Count;
        foreach (var ev in fresh)
            await notifier.NotifyAsync(state.RunId, Translate(ev.Type), ev.NodeId, ev.Message, ct);
        // S16 (аудит 2026-12-29): успешный run завершён навсегда — счётчик больше не нужен
        // (иначе _published растёт бесконечно). Failed/Cancelled/Paused оставляем: run может быть
        // возобновлён (resume) и продолжит досылать только новые события.
        if (state.Status is RunStatus.Succeeded)
            _published.TryRemove(state.RunId, out _);
    }

    private static string Translate(string type) => type switch
    {
        "node.started" => "block.started",
        "node.succeeded" or "node.failed" or "node.skipped" => "block.completed",
        _ => type, // run.started/run.succeeded/run.failed/run.cancelled/run.paused/run.resumed
    };

    public Task<RunState?> GetAsync(string runId, CancellationToken ct = default)
        => new DbRunStore(options).GetAsync(runId, ct);

    public Task<IReadOnlyList<RunState>> ListAsync(string? workflowId = null, CancellationToken ct = default)
        => new DbRunStore(options).ListAsync(workflowId, ct);

    public Task<RunPage> PageAsync(int skip, int take, string? workflowId = null, RunStatus? status = null,
        string? tenantId = null, string? userId = null, CancellationToken ct = default)
        => new DbRunStore(options).PageAsync(skip, take, workflowId, status, tenantId, userId, ct);
}
