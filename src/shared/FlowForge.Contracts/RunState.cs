namespace FlowForge.Contracts;

/// <summary>
/// Состояния Run (§9 ТЗ, docs/m0/run-state-machine.md): durable state machine в PostgreSQL.
/// </summary>
public enum RunState
{
    Created = 0,
    Scheduled = 1,
    Running = 2,
    Waiting = 3,      // Approval/Form/Chat/Sleep
    Paused = 4,
    Retrying = 5,     // retry-from-node (pin)
    Succeeded = 6,
    Failed = 7,
    Canceled = 8,
    Rejected = 9,     // не прошёл валидацию/лимиты при старте
}

public static class RunStateTransitions
{
    /// <summary>Разрешённые переходы state machine. Расширение — только через ADR.</summary>
    public static readonly IReadOnlyDictionary<RunState, RunState[]> Allowed = new Dictionary<RunState, RunState[]>
    {
        [RunState.Created] = [RunState.Scheduled, RunState.Rejected],
        [RunState.Scheduled] = [RunState.Running, RunState.Canceled],
        [RunState.Running] = [RunState.Waiting, RunState.Paused, RunState.Succeeded, RunState.Failed, RunState.Canceled],
        [RunState.Waiting] = [RunState.Running, RunState.Canceled],
        [RunState.Paused] = [RunState.Running, RunState.Canceled],
        [RunState.Retrying] = [RunState.Running, RunState.Failed],
        [RunState.Failed] = [RunState.Retrying],
    };
}
