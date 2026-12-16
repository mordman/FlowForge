using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace FlowForge.GraphEngine;

/// <summary>Хранилище durable-состояний Run (§9). PG-реализация — M1.3b; это in-memory для движка/тестов.</summary>
public interface IRunStore
{
    Task SaveAsync(RunState state, CancellationToken ct = default);

    Task<RunState?> GetAsync(string runId, CancellationToken ct = default);

    Task<IReadOnlyList<RunState>> ListAsync(string? workflowId = null, CancellationToken ct = default);
}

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
