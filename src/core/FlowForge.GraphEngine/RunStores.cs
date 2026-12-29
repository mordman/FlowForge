using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace FlowForge.GraphEngine;

/// <summary>Хранилище durable-состояний Run (§9). PG-реализация — M1.3b; это in-memory для движка/тестов.</summary>
public interface IRunStore
{
    Task SaveAsync(RunState state, CancellationToken ct = default);

    Task<RunState?> GetAsync(string runId, CancellationToken ct = default);

    Task<IReadOnlyList<RunState>> ListAsync(string? workflowId = null, CancellationToken ct = default);

    /// <summary>Follow-up B (M3): страница запусков — SQL-пагинация/фильтры вместо полной выборки ListAsync.</summary>
    Task<RunPage> PageAsync(int skip, int take, string? workflowId = null, RunStatus? status = null,
        string? tenantId = null, string? userId = null, CancellationToken ct = default);
}

/// <summary>Follow-up B (M3): лёгкая строка запуска для списка — без JSON-полей узлов/буферов.</summary>
public sealed record RunRow(
    string RunId, string WorkflowId, string WorkflowName, string TenantId, string UserId,
    RunStatus Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Error,
    int NodesTotal, int NodesSucceeded, int NodesFailed);

/// <summary>Follow-up B (M3): страница запусков: Total — по фильтру (без Skip/Take), Items — страница.</summary>
public sealed record RunPage(int Total, IReadOnlyList<RunRow> Items);

public sealed class InMemoryRunStore : IRunStore
{
    private readonly ConcurrentDictionary<string, RunState> _runs = new(StringComparer.Ordinal);

    public Task SaveAsync(RunState state, CancellationToken ct = default)
    {
        _runs[state.RunId] = state;
        return Task.CompletedTask;
    }

    public Task<RunState?> GetAsync(string runId, CancellationToken ct = default)
        => Task.FromResult(_runs.TryGetValue(runId, out var state) ? state : null);

    public Task<IReadOnlyList<RunState>> ListAsync(string? workflowId = null, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RunState>>(
            [.. _runs.Values
                .Where(r => workflowId is null || r.WorkflowId == workflowId)
                .OrderBy(r => r.StartedAt)]);

    public Task<RunPage> PageAsync(int skip, int take, string? workflowId = null, RunStatus? status = null,
        string? tenantId = null, string? userId = null, CancellationToken ct = default)
    {
        IEnumerable<RunState> query = _runs.Values;
        if (workflowId is not null)
            query = query.Where(r => r.WorkflowId == workflowId);
        if (status is not null)
            query = query.Where(r => r.Status == status);
        if (tenantId is not null)
            query = query.Where(r => r.TenantId == tenantId);
        if (userId is not null)
            query = query.Where(r => r.UserId == userId);
        List<RunState> ordered = [.. query.OrderByDescending(r => r.StartedAt)];
        List<RunRow> items = [.. ordered.Skip(Math.Max(0, skip)).Take(Math.Max(0, take)).Select(ToRow)];
        return Task.FromResult(new RunPage(ordered.Count, items));
    }

    private static RunRow ToRow(RunState s) => new(
        s.RunId, s.WorkflowId, s.WorkflowName, s.TenantId, s.UserId,
        s.Status, s.StartedAt, s.FinishedAt, s.Error,
        s.NodeStates.Count,
        s.NodeStates.Values.Count(n => n.Status == NodeStatus.Succeeded),
        s.NodeStates.Values.Count(n => n.Status == NodeStatus.Failed));
}

/// <summary>Репозиторий определений сценариев (для SubWorkflow и API M1.3c; PG — M1.3b).</summary>
public interface IWorkflowRepository
{
    Task SaveAsync(WorkflowDefinition definition, CancellationToken ct = default);

    Task<WorkflowDefinition?> GetAsync(string workflowId, string? version = null, CancellationToken ct = default);

    Task<IReadOnlyList<WorkflowDefinition>> ListAsync(CancellationToken ct = default);
}

public sealed class InMemoryWorkflowRepository : IWorkflowRepository
{
    private readonly ConcurrentDictionary<string, WorkflowDefinition> _workflows = new(StringComparer.Ordinal);

    public Task SaveAsync(WorkflowDefinition definition, CancellationToken ct = default)
    {
        _workflows[definition.Id] = definition;
        return Task.CompletedTask;
    }

    public Task<WorkflowDefinition?> GetAsync(string workflowId, string? version = null, CancellationToken ct = default)
        => Task.FromResult(_workflows.TryGetValue(workflowId, out var definition) ? definition : null);

    public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WorkflowDefinition>>([.. _workflows.Values.OrderBy(w => w.Id)]);
}
