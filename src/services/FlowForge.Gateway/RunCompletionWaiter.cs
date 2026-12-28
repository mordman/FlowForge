using System.Collections.Concurrent;
using FlowForge.GraphEngine;

namespace FlowForge.Gateway;

/// <summary>
/// Follow-up B (M2): событийное ожидание терминального статуса run. BroadcastingRunStore
/// завершает ожидание при сохранении Succeeded/Failed/Cancelled — вебхук-режим lastNode
/// больше не busy-pollит БД (100 мс × 300 итераций). Таймаут — на вызывающей стороне (WaitAsync).
/// </summary>
public sealed class RunCompletionWaiter
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RunState>> _waiters = new(StringComparer.Ordinal);

    /// <summary>Зарегистрировать ожидание ДО старта run — терминальный сейв не проскочит.</summary>
    public TaskCompletionSource<RunState> Register(string runId)
    {
        var tcs = new TaskCompletionSource<RunState>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters[runId] = tcs;
        return tcs;
    }

    /// <summary>Терминальный сейв состояния — разбудить ждущего (если есть). Вызывает BroadcastingRunStore.</summary>
    public void TryComplete(RunState state)
    {
        if (state.Status is not (RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled))
            return;
        if (_waiters.TryRemove(state.RunId, out var tcs))
            tcs.TrySetResult(state);
    }

    /// <summary>Снять регистрацию (ответ не ждёт завершения / таймаут) — не течь словарём.</summary>
    public void Remove(string runId) => _waiters.TryRemove(runId, out _);
}
