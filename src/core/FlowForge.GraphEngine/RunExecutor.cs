using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FlowForge.Blocks;
using FlowForge.Expressions;
using Microsoft.Extensions.DependencyInjection;

namespace FlowForge.GraphEngine;

/// <summary>
/// Движок графа (§5.1, §8, §9): исполняет DAG сценария — планирование Batch, itemMode/executeOnce,
/// onError, ветвление по портам, контейнеры (SubWorkflow/TryCatchFinally/Retry), чекпойнты после
/// commit узла, cancel/pause/resume. Узлы исполняются через конвейер §12 (BlockPipeline).
/// </summary>
public sealed class RunExecutor(
    BlockRegistry registry,
    BlockPipeline pipeline,
    IServiceProvider services,
    IRunStore runStore,
    ICheckpointStore checkpointStore,
    IWorkflowRepository workflowRepository)
{
    private const int MaxSubWorkflowDepth = 5;
    private const int DefaultNodeTimeoutMs = 30_000;
    private static readonly ExpressionEngine ExprEngine = new();

    public IReadOnlyList<string> ActiveRuns => [.. _controls.Keys];
    private readonly ConcurrentDictionary<string, RunControl> _controls = new(StringComparer.Ordinal);

    public async Task<RunState> ExecuteAsync(
        WorkflowDefinition workflow, RunOptions? options = null, CancellationToken ct = default)
        => await ExecuteAsync(workflow, options, depth: 0, ct);

    private async Task<RunState> ExecuteAsync(
        WorkflowDefinition workflow, RunOptions? options, int depth, CancellationToken ct)
    {
        options ??= RunOptions.Default;
        var graph = new WorkflowGraph(workflow.Nodes, workflow.Edges, workflow.Groups);
        graph.ValidateBlocks(registry, workflow.Id);

        var state = new RunState
        {
            RunId = options.RunId ?? "run-" + Guid.NewGuid().ToString("N")[..12],
            WorkflowId = workflow.Id,
            WorkflowVersion = workflow.Version,
            WorkflowName = workflow.Metadata.Name,
            TenantId = options.TenantId,
            UserId = options.UserId,
            CorrelationId = options.CorrelationId,
            Status = RunStatus.Running,
        };
        foreach (var (name, value) in EffectiveParams(workflow, options))
            state.Params[name] = value;
        foreach (var node in graph.Nodes.Values)
            state.SetNode(node.Id, NodeRunState.PendingState(node.Id));

        var rc = new RunContext(graph, state, SeedVars(workflow), options, depth: depth,
            maxConcurrency: Math.Max(1, workflow.Settings.MaxConcurrency),
            executionTimeoutMs: workflow.Settings.ExecutionTimeoutMs);
        SeedTriggers(graph, rc, options);

        await RunWavesAsync(rc, ct);
        return state;
    }

    public Task CancelAsync(string runId)
    {
        if (_controls.TryGetValue(runId, out var control))
            control.CancelRequested = true;
        return Task.CompletedTask;
    }

    public Task PauseAsync(string runId)
    {
        if (_controls.TryGetValue(runId, out var control))
            control.PauseRequested = true;
        return Task.CompletedTask;
    }

    /// <summary>Продолжить Run после сбоя/паузы: завершённые узлы не исполняются повторно (§9).</summary>
    public async Task<RunState> ResumeAsync(
        string runId, JsonObject? externalEvent = null, CancellationToken ct = default)
    {
        var state = await runStore.GetAsync(runId, ct)
            ?? throw new KeyNotFoundException($"Run {runId} не найден");
        if (state.Status is not (RunStatus.Failed or RunStatus.Paused or RunStatus.Cancelled))
            throw new InvalidOperationException($"Run {runId} в статусе {state.Status} — resume недоступен");

        // S7 (аудит 2026-12-29): resume пиннит версию сценария, с которой run стартовал, —
        // иначе активация успеет переключить CurrentVersion и граф сместится под запущенный run
        var definition = await workflowRepository.GetAsync(state.WorkflowId, state.WorkflowVersion, ct)
            ?? throw new KeyNotFoundException($"Сценарий {state.WorkflowId} не найден (нужен IWorkflowRepository)");
        var graph = new WorkflowGraph(definition.Nodes, definition.Edges, definition.Groups);
        graph.ValidateBlocks(registry, definition.Id);

        var rc = new RunContext(graph, state, SeedVars(definition), RunOptions.Default, depth: 0,
            maxConcurrency: Math.Max(1, definition.Settings.MaxConcurrency),
            executionTimeoutMs: definition.Settings.ExecutionTimeoutMs)
        {
            Resumed = true,
        };
        if (externalEvent is not null && state.WaitingNode is { Length: > 0 } waiting)
        {
            rc.Vars.Set(WaitVar(waiting), externalEvent, "run");
            state.WaitingNode = null;
            state.WaitingEventKey = null;
            state.Log("run.event", waiting, "внешнее событие доставлено");
        }
        foreach (var (nodeId, buffers) in state.Buffers)
            foreach (var buffer in buffers)
                rc.AddBuffer(nodeId, buffer);
        // B4-полный (аудит 2026-12-29): reconcile по журналу эффектов. Узел, застрявший
        // в Running/Failed при крэше «после сайд-эффекта, до сохранения состояния», —
        // не переисполняется: эффект уже завершён (outbox-запись журнала несёт payload
        // результата), узел восстанавливается в Succeeded с выходами из записи.
        if (services.GetService<IEffectJournal>() is { } journal)
            await ReconcileInterruptedNodesAsync(rc, journal, ct);
        foreach (var nodeId in graph.Nodes.Keys.Where(id => state.Node(id).Status is NodeStatus.Running or NodeStatus.Failed))
            state.SetNode(nodeId, NodeRunState.PendingState(nodeId) with { Attempt = state.Node(nodeId).Attempt });
        rc.RebuildNodeOutputs();

        state.Status = RunStatus.Running;
        state.Error = null;
        state.Log("run.resumed", null, "продолжение с чекпойнтов");

        await RunWavesAsync(rc, ct);
        return state;
    }

    /// <summary>B4-полный (аудит 2026-12-29): узлы с завершённым эффектом в журнале
    /// не переисполняются при resume — выходы восстанавливаются из outbox-payload записи
    /// (крэш между сайд-эффектом и сохранением RunState). Контейнеры/конструкты журналом
    /// не покрываются (исполняются движком, а не конвейером) и не участвуют.</summary>
    private async Task ReconcileInterruptedNodesAsync(RunContext rc, IEffectJournal journal, CancellationToken ct)
    {
        var interrupted = rc.Graph.Nodes.Keys
            .Where(id => rc.State.Node(id).Status is NodeStatus.Running or NodeStatus.Failed)
            .ToHashSet(StringComparer.Ordinal);
        if (interrupted.Count == 0)
            return;

        var completed = (await journal.GetByRunAsync(rc.State.RunId, ct))
            .Where(e => e.Status == "completed" && e.ResultJson is { Length: > 0 }
                && interrupted.Contains(e.BlockId))
            .GroupBy(e => e.BlockId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g
                .OrderByDescending(e => e.CompletedAt ?? e.WrittenAt)
                .First());

        foreach (var (nodeId, effect) in completed)
        {
            var def = rc.Graph.Node(nodeId);
            if (EngineConstructs.All.Contains(def.Type))
                continue;   // контейнеры не проходят конвейер — записей быть не должно, страховка

            var outputs = BlockResultJson.DeserializePorts(effect.ResultJson!);
            var node = rc.State.Node(nodeId);
            rc.State.SetNode(nodeId, node with
            {
                Status = NodeStatus.Succeeded,
                Outputs = outputs,
                Error = null,
                FinishedAt = effect.CompletedAt ?? DateTimeOffset.UtcNow,
            });
            rc.State.Log("node.reconciled", nodeId,
                $"эффект уже завершён (журнал {effect.Id[..Math.Min(8, effect.Id.Length)]}); повторное исполнение пропущено");
            rc.PublishOutputs(nodeId, outputs);
            DispatchOutputs(rc, def, outputs);   // буферы приёмников при крэше не сохранились
        }
    }

    private async Task RunWavesAsync(RunContext rc, CancellationToken ct)
    {
        var control = _controls.GetOrAdd(rc.State.RunId, _ => new RunControl());
        rc.Control = control;
        if (!rc.Resumed)
            rc.State.Log("run.started", null, $"сценарий {rc.State.WorkflowId} v{rc.State.WorkflowVersion}");
        await runStore.SaveAsync(rc.State, ct);

        // S8 (аудит 2026-12-29): executionTimeoutMs (§1.6) — наконец enforcement: linked CTS
        // обрывает run по таймауту сценария (раньше поле парсилось, но не применялось)
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1_000, rc.ExecutionTimeoutMs)));

        try
        {
            await ExecuteWavesAsync(rc, timeoutCts.Token);
            rc.State.Status = RunStatus.Succeeded;
            rc.State.FinishedAt = DateTimeOffset.UtcNow;
            rc.State.Log("run.succeeded", null, $"узлов: {rc.Graph.Nodes.Count}");
        }
        catch (OperationCanceledException) when (control.CancelRequested)
        {
            rc.State.Status = RunStatus.Cancelled;
            rc.State.FinishedAt = DateTimeOffset.UtcNow;
            rc.State.Log("run.cancelled", null, "отмена по запросу");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // S8: таймаут сценария, а не отмена — фиксируем Failed с явной причиной
            rc.State.Status = RunStatus.Failed;
            rc.State.Error = $"executionTimeoutMs={rc.ExecutionTimeoutMs} превышен — run прерван";
            rc.State.FinishedAt = DateTimeOffset.UtcNow;
            rc.State.Log("run.failed", null, rc.State.Error);
            await RunCompensationsAsync(rc, CancellationToken.None);   // §9 M5.2c: сага-откат
        }
        catch (RunPausedException)
        {
            rc.State.Status = RunStatus.Paused;
            rc.State.Log("run.paused", null, "пауза; буферы сохранены в состоянии Run");
        }
        catch (Exception ex)
        {
            rc.State.Status = RunStatus.Failed;
            rc.State.Error = ex.Message;
            rc.State.FinishedAt = DateTimeOffset.UtcNow;
            rc.State.Log("run.failed", null, ex.Message);
            await RunCompensationsAsync(rc, ct);   // §9 M5.2c: сага-откат
        }
        finally
        {
            _controls.TryRemove(rc.State.RunId, out _);
            await runStore.SaveAsync(rc.State, CancellationToken.None);
        }
    }

    /// <summary>Волновое планирование: готовые узлы → конвейер (ограничение maxConcurrency).</summary>
    private readonly ConcurrentDictionary<string, Dictionary<string, SemaphoreSlim>> _groupGates = new();

    /// <summary>§5.2: семафоры групп исполнения — общий лимит параллельности группы;
    /// шарятся между основным графом и регионами контейнеров одного run.</summary>
    private Dictionary<string, SemaphoreSlim> CreateGroupGates(WorkflowGraph graph)
    {
        var gates = new Dictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        foreach (var group in graph.GroupDefs.Where(g => g.Concurrency is { } limit && limit > 0))
            gates[group.Id] = new SemaphoreSlim(Math.Max(1, group.Concurrency.Value));
        return gates;
    }

    private async Task ExecuteWavesAsync(RunContext rc, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(rc.MaxConcurrency);
        _groupGates.AddOrUpdate(rc.State.RunId, _ => CreateGroupGates(rc.Graph),
            (_, existing) => existing);   // регионы переиспользуют лимиты групп run
        try
        {
        while (true)
        {
            CheckControl(rc, ct);
            var pending = PendingNodes(rc);
            if (pending.Count == 0)
                return;

            var ready = pending.Where(IsReady(rc)).ToList();
            if (ready.Count == 0)
            {
                var changed = ResolveDeadlocks(rc);
                pending = PendingNodes(rc);
                if (pending.Count == 0)
                    return;                       // всё терминально (skipped включены)
                ready = pending.Where(IsReady(rc)).ToList();
                if (ready.Count == 0)
                {
                    if (changed)
                        continue;                // пропуск узлов — сам по себе прогресс
                    var blocked = string.Join(", ", pending);
                    throw new InvalidOperationException(
                        $"движок: узлы заблокированы без прогресса ({blocked})");
                }
            }

            await Task.WhenAll(ready.Select(node => ExecuteNodeSafelyAsync(rc, node, gate, ct)));
            await runStore.SaveAsync(rc.State, ct);
        }
        }
        finally
        {
            _groupGates.TryRemove(rc.State.RunId, out _);   // run/регион завершён — лимиты групп свободны
        }
    }

    private static Func<string, bool> IsReady(RunContext rc)
        => nodeId =>
        {
            var buffers = rc.BuffersOf(nodeId);
            var inEdges = rc.Graph.InEdges(nodeId);
            if (inEdges.Count == 0)
                return true;                          // триггер — активируется сидом
            if (buffers.Count == 0)
                return false;

            var activation = rc.Graph.Node(nodeId).Activation
                ?? (rc.Graph.Node(nodeId).Type is "FLW.Merge" or "FLW.Join" ? "all" : "any");
            if (activation == "any")
                return buffers.Any(b => b.Kind != "skipped");   // только маркер — не запуск

            var sources = inEdges.Select(e => WorkflowGraph.SplitPort(e.From).Node).ToHashSet(StringComparer.Ordinal);
            var deliveredFrom = buffers.Select(b => b.FromNode).ToHashSet(StringComparer.Ordinal);
            return sources.All(deliveredFrom.Contains);
        };

    private List<string> PendingNodes(RunContext rc)
        => [.. rc.Graph.Nodes.Keys
            .Where(id => rc.Subset is null || rc.Subset.Contains(id))
            .Where(id => rc.State.Node(id).Status == NodeStatus.Pending)];

    /// <summary>Ветви, которые уже не пришлют партию: пропуск узлов и маркеры skipped (§1.4 all).
    /// Возвращает true, если состояние изменилось (прогресс для планировщика).</summary>
    private bool ResolveDeadlocks(RunContext rc)
    {
        var changedAny = false;
        bool changed;
        do
        {
            changed = false;
            foreach (var nodeId in PendingNodes(rc))
            {
                var buffers = rc.BuffersOf(nodeId);
                var hasAnyDelivery = buffers.Count > 0;
                var inEdges = rc.Graph.InEdges(nodeId);
                var allSourcesTerminal = inEdges.All(edge =>
                {
                    var (fromNode, _) = WorkflowGraph.SplitPort(edge.From);
                    var status = rc.State.Node(fromNode).Status;
                    return status is NodeStatus.Succeeded or NodeStatus.Failed or NodeStatus.Skipped;
                });

                if (!hasAnyDelivery && allSourcesTerminal && inEdges.Count > 0)
                {
                    rc.State.SetNode(nodeId, rc.State.Node(nodeId) with { Status = NodeStatus.Skipped });
                    rc.State.Log("node.skipped", nodeId, "ветвь не активирована");
                    PropagateSkipped(rc, nodeId);
                    changed = true;
                }
                else if (hasAnyDelivery && allSourcesTerminal)
                {
                    var node = rc.Graph.Node(nodeId);
                    var policy = node.MissingBranchPolicy ?? "wait";
                    if (policy is "skip" or "empty")
                    {
                        var delivered = buffers.Select(b => b.FromNode).ToHashSet(StringComparer.Ordinal);
                        var added = false;
                        foreach (var edge in inEdges.Where(e =>
                                     !delivered.Contains(WorkflowGraph.SplitPort(e.From).Node)))
                        {
                            var (fromNode, fromPort) = WorkflowGraph.SplitPort(edge.From);
                            rc.AddBuffer(nodeId, new NodeBuffer(
                                fromNode, fromPort, "skipped", policy == "empty" ? [new JsonObject()] : []));
                            added = true;
                        }

                        if (added)
                            changed = true;
                    }
                }
            }

            if (changed)
                changedAny = true;
        }
        while (changed);

        return changedAny;
    }

    private void PropagateSkipped(RunContext rc, string nodeId)
    {
        foreach (var edge in rc.Graph.OutEdges(nodeId))
        {
            var target = WorkflowGraph.SplitPort(edge.To).Node;
            if (rc.State.Node(target).Status != NodeStatus.Pending)
                continue;
            var (_, fromPort) = WorkflowGraph.SplitPort(edge.From);
            rc.AddBuffer(target, new NodeBuffer(nodeId, fromPort, "skipped", []));
        }
    }

    private async Task ExecuteNodeSafelyAsync(
        RunContext rc, string nodeId, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            CheckControl(rc, ct);
            if (_groupGates.TryGetValue(rc.State.RunId, out var gates)
                && rc.Graph.Nodes[nodeId].Group is { Length: > 0 } group
                && gates.TryGetValue(group, out var groupGate))
            {
                await groupGate.WaitAsync(ct);               // §5.2: лимит группы
                try
                {
                    await ExecuteNodeAsync(rc, nodeId, ct);
                }
                finally
                {
                    groupGate.Release();
                }
            }
            else
            {
                await ExecuteNodeAsync(rc, nodeId, ct);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ExecuteNodeAsync(RunContext rc, string nodeId, CancellationToken ct)
    {
        var def = rc.Graph.Node(nodeId);
        var attempt = rc.State.Node(nodeId).Attempt + 1;
        rc.State.SetNode(nodeId, rc.State.Node(nodeId) with
        {
            Status = NodeStatus.Running,
            Attempt = attempt,
            StartedAt = DateTimeOffset.UtcNow,
        });
        rc.State.Log("node.started", nodeId, def.Type);

        try
        {
            var outputs = await ExecuteCoreAsync(rc, def, attempt, ct);
            rc.State.SetNode(nodeId, rc.State.Node(nodeId) with
            {
                Status = NodeStatus.Succeeded,
                Outputs = outputs,
                FinishedAt = DateTimeOffset.UtcNow,
            });
            rc.State.Log("node.succeeded", nodeId,
                $"порты: {string.Join(",", outputs.Keys.OrderBy(k => k, StringComparer.Ordinal))}");
            rc.PublishOutputs(nodeId, outputs);

            if (def.Checkpoint)
            {
                await checkpointStore.SaveAsync(new BlockCheckpoint(
                    rc.State.RunId, nodeId, def.Type, attempt,
                    $"run:{rc.State.RunId}/block:{nodeId}", DateTimeOffset.UtcNow), ct);
            }

            DispatchOutputs(rc, def, outputs);

            // B4 (аудит 2026-12-29): durable-состояние фиксируется после каждого узла (не только
            // волны) — крэш в середине волны не переисполняет успешные узлы при resume
            await SaveStateAsync(rc, ct);
        }
        catch (RunPausedException)
        {
            throw;   // ожидание внешнего события (§4.16) — не падение узла
        }
        catch (Exception ex)
        {
            rc.State.SetNode(nodeId, rc.State.Node(nodeId) with
            {
                Status = NodeStatus.Failed,
                Error = ex.Message,
                FinishedAt = DateTimeOffset.UtcNow,
            });
            rc.State.Log("node.failed", nodeId, ex.Message);

            if (!DispatchFailure(rc, def))
            {
                await SaveStateAsync(rc, CancellationToken.None);   // B4: фиксация неудачи узла
                throw;
            }
        }
    }

    /// <summary>B4 (аудит 2026-12-29): сохранение состояния после каждого узла (не только волны) —
    /// крэш в середине волны не переисполняет успешные узлы при resume. Сериализация семафором:
    /// параллельные узлы волны не звут DbRunStore (EF) одновременно.</summary>
    private async Task SaveStateAsync(RunContext rc, CancellationToken ct)
    {
        if (rc.Control is not { } control)
            return;
        await control.SaveGate.WaitAsync(ct);
        try
        {
            await runStore.SaveAsync(rc.State, ct);
        }
        finally
        {
            control.SaveGate.Release();
        }
    }

    private async Task<Dictionary<string, List<JsonObject>>> ExecuteCoreAsync(
        RunContext rc, GraphNodeDef def, int attempt, CancellationToken ct)
    {
        if (EngineConstructs.All.Contains(def.Type))
            return await ExecuteConstructAsync(rc, def, ct);

        var items = TakeInputItems(rc, def);
        var outputs = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        var errors = new List<JsonObject>();
        var timeoutMs = Math.Max(1_000, def.Policies?.TimeoutMs ?? DefaultNodeTimeoutMs);

        async Task CallAsync(IReadOnlyList<JsonObject> batch)
        {
            var block = registry.Resolve(def.Type);
            var ctx = BuildContext(rc, def, batch, attempt);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);
            var result = await pipeline.ExecuteAsync(services, block, ctx, linked.Token);
            foreach (var (port, portItems) in result.EffectivePorts)
                foreach (var portItem in portItems)
                {
                    lock (outputs)
                    {
                        outputs.TryAdd(port, []);
                        outputs[port].Add(CloneJson(portItem.Json));
                    }
                }
        }

        if (items.Count == 0)
        {
            await CallAsync([]);
            return outputs;
        }

        if (def.ExecuteOnce)
        {
            await CallAsync([items[0]]);
            return outputs;
        }

        if (def.ItemMode == "perItem")
        {
            var parallel = Math.Clamp(def.Config.Get<int?>("parallel") ?? 1, 1, 32);
            if (parallel <= 1)
            {
                foreach (var item in items)
                    await RunPerItemAsync(rc, def, item, attempt, outputs, errors, timeoutMs, ct);
            }
            else
            {
                using var gate = new SemaphoreSlim(parallel);
                await Task.WhenAll(items.Select(async item =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        await RunPerItemAsync(rc, def, item, attempt, outputs, errors, timeoutMs, ct);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }));
            }

            if (errors.Count > 0)
            {
                if (def.OnError != "continueErrorOutput")
                    throw new InvalidOperationException(
                        $"{def.Type}: ошибка item не изолирована ({errors.Count} шт., itemMode=perItem без onError=continueErrorOutput)");
                outputs[WorkflowGraph.ErrorPort] = [.. errors];
            }

            return outputs;
        }

        await CallAsync(items);
        return outputs;
    }

    private async Task RunPerItemAsync(
        RunContext rc, GraphNodeDef def, JsonObject item, int attempt,
        Dictionary<string, List<JsonObject>> outputs, List<JsonObject> errors,
        int timeoutMs, CancellationToken ct)
    {
        var block = registry.Resolve(def.Type);
        var ctx = BuildContext(rc, def, [item], attempt);
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);
            var result = await pipeline.ExecuteAsync(services, block, ctx, linked.Token);
            foreach (var (port, portItems) in result.EffectivePorts)
                foreach (var portItem in portItems)
                    lock (outputs)
                    {
                        outputs.TryAdd(port, []);
                        outputs[port].Add(CloneJson(portItem.Json));
                    }
        }
        catch (Exception ex) when (def.OnError == "continueErrorOutput")
        {
            var errorItem = CloneJson(item);
            errorItem["__error"] = new JsonObject { ["code"] = "ITEM_FAILED", ["message"] = ex.Message };
            lock (errors)
            {
                errors.Add(errorItem);
            }
        }
    }

    private BlockContext BuildContext(
        RunContext rc, GraphNodeDef def, IReadOnlyList<JsonObject> items, int attempt)
    {
        var policies = def.Policies ?? BlockPolicies.Default;
        string? idempotencyKey = null;
        if (def.IdempotencyKey is { Length: > 0 })
        {
            var ectx = new ExpressionContext
            {
                Json = items.FirstOrDefault(),
                Vars = rc.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
                Params = rc.ParamsSnapshot(),
                RunId = rc.State.RunId,
                WorkflowId = rc.State.WorkflowId,
                NodeId = def.Id,
            };
            idempotencyKey = ExprEngine.Interpolate(def.IdempotencyKey, ectx);
        }

        return new BlockContext(
            RunId: rc.State.RunId,
            BlockId: def.Id,
            TenantId: rc.State.TenantId,
            Input: new Batch([.. items.Select(json => new Item(json))]),
            Config: def.Config,
            Vars: rc.Vars,
            Credentials: services.GetRequiredService<ICredentialResolver>(),
            Binary: services.GetRequiredService<IBinaryStore>(),
            Db: services.GetRequiredService<IDbProviderFactory>(),
            Http: services.GetRequiredService<IHttpClientFactory>(),
            Chat: services.GetService<IChatSessionStore>(),
            ChatNotifier: services.GetService<IChatNotifier>(),
            Vectors: services.GetService<IVectorStore>(),
            Hardware: services.GetService<IHardwareGateway>(),
            Ct: CancellationToken.None,
            BlockType: def.Type,
            BlockVersion: def.Version,
            WorkflowId: rc.State.WorkflowId,
            WorkflowVersion: rc.State.WorkflowVersion,
            UserId: rc.State.UserId,
            CorrelationId: rc.State.CorrelationId ?? "",
            Attempt: attempt,
            Policies: policies,
            IdempotencyKey: idempotencyKey,
            Checkpoint: def.Checkpoint,
            NodeOutputs: rc.NodeOutputsSnapshot(),
            Params: rc.ParamsSnapshot());
    }

    /// <summary>Забрать вход узла: конкатенация партий data/control-буферов; skipped даёт items
    /// только при политике empty (§1.4).</summary>
    private static IReadOnlyList<JsonObject> TakeInputItems(RunContext rc, GraphNodeDef def)
    {
        var buffers = rc.BuffersOf(def.Id);
        rc.ClearBuffers(def.Id);
        return [.. buffers
            .Where(b => b.Kind != "skipped" || b.Items.Count > 0)
            .SelectMany(b => b.Items)
            .Select(CloneJson)];
    }

    private void DispatchOutputs(
        RunContext rc, GraphNodeDef def, Dictionary<string, List<JsonObject>> outputs)
    {
        foreach (var (port, items) in outputs)
            foreach (var edge in rc.Graph.OutEdges(def.Id).Where(e =>
                     {
                         var (_, fromPort) = WorkflowGraph.SplitPort(e.From);
                         return fromPort == port && e.Condition == "onSuccess";   // условные — в DispatchConditionals/DispatchFailure
                     }))
            {
                var target = WorkflowGraph.SplitPort(edge.To).Node;
                var payload = edge.Type == "control" ? [] : items;   // control: только активация (§5.1)
                Deliver(rc, target, new NodeBuffer(def.Id, port, edge.Type, payload));
            }

        DispatchConditionals(rc, def, outputs, failed: false);
    }

    /// <summary>Условные рёбра (§5.1): onCompletion — всегда после терминала узла;
    /// expression — логическое выражение над $json/$('Узел') источника.</summary>
    private void DispatchConditionals(
        RunContext rc, GraphNodeDef def, Dictionary<string, List<JsonObject>> outputs, bool failed)
    {
        foreach (var edge in rc.Graph.OutEdges(def.Id).Where(e =>
                     e.Condition is "onCompletion" or "expression"
                     && WorkflowGraph.SplitPort(e.From).Port == WorkflowGraph.MainPort))
        {
            if (edge.Condition == "onCompletion" && !failed)
            {
                var target = WorkflowGraph.SplitPort(edge.To).Node;
                Deliver(rc, target, new NodeBuffer(def.Id, WorkflowGraph.MainPort, "control", []));
                continue;
            }

            if (edge.Condition == "expression" && !failed && edge.Expr is { Length: > 0 })
            {
                var ectx = new ExpressionContext
                {
                    Json = outputs.GetValueOrDefault(WorkflowGraph.MainPort)?.FirstOrDefault(),
                    NodeOutputs = rc.NodeOutputsSnapshot(),
                    Params = rc.ParamsSnapshot(),
                    Vars = rc.Vars.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.Value),
                    RunId = rc.State.RunId,
                    WorkflowId = rc.State.WorkflowId,
                    NodeId = def.Id,
                };
                if (ExprEngine.IsTrue(edge.Expr, ectx))
                {
                    var target = WorkflowGraph.SplitPort(edge.To).Node;
                    Deliver(rc, target, new NodeBuffer(def.Id, WorkflowGraph.MainPort, "control", []));
                }
            }
        }
    }

    /// <summary>Ошибка узла: data-партия на error-порт и/или control-активация onFailure-рёбер.</summary>
    private bool DispatchFailure(RunContext rc, GraphNodeDef def)
    {
        var failureEdges = rc.Graph.OutEdges(def.Id).Where(e =>
        {
            var (_, fromPort) = WorkflowGraph.SplitPort(e.From);
            return fromPort == WorkflowGraph.ErrorPort || e.Condition == "onFailure";
        }).ToList();

        var nodeState = rc.State.Node(def.Id);
        foreach (var edge in failureEdges)
        {
            var target = WorkflowGraph.SplitPort(edge.To).Node;
            var (_, fromPort) = WorkflowGraph.SplitPort(edge.From);
            var errorItem = new JsonObject
            {
                ["__error"] = new JsonObject
                {
                    ["code"] = "NODE_FAILED",
                    ["message"] = nodeState.Error ?? "ошибка узла",
                },
                ["runId"] = rc.State.RunId,
                ["blockId"] = def.Id,
                ["blockType"] = def.Type,
                ["attempt"] = nodeState.Attempt,
            };
            Deliver(rc, target, new NodeBuffer(
                def.Id, fromPort, edge.Type, edge.Type == "data" ? [errorItem] : []));
        }

        // onCompletion активируется и при падении узла (§5.1: завершение = success|failure)
        foreach (var edge in rc.Graph.OutEdges(def.Id).Where(e =>
                     e.Condition == "onCompletion"
                     && WorkflowGraph.SplitPort(e.From).Port == WorkflowGraph.MainPort))
        {
            var target = WorkflowGraph.SplitPort(edge.To).Node;
            Deliver(rc, target, new NodeBuffer(def.Id, WorkflowGraph.MainPort, "control", []));
        }

        return failureEdges.Count > 0;
    }

    private async Task<Dictionary<string, List<JsonObject>>> ExecuteConstructAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
        => def.Type switch
        {
            "FLW.SubWorkflow" => await ExecuteSubWorkflowAsync(rc, def, ct),
            "FLW.TryCatchFinally" => await ExecuteTryCatchFinallyAsync(rc, def, ct),
            "FLW.Retry" => await ExecuteRetryAsync(rc, def, ct),
            "DB.DbTransaction" => await ExecuteDbTransactionAsync(rc, def, ct),
            "FLW.WaitEvent" => await ExecuteWaitEventAsync(rc, def, ct),
            "INT.ApprovalRequest" => await ExecuteApprovalRequestAsync(rc, def, ct),
            _ => throw new InvalidOperationException($"неизвестный контейнер {def.Type}"),
        };


    /// <summary>§9 M5.2c: сага-откат — при Failed исполняет регистрации из
    /// workflow-переменной __compensations (FLW.Compensate) в обратном порядке;
    /// каждая компенсация — суб-сценарий subWorkflowId с params. Ошибки
    /// компенсаций логируются (run.compensation_failed) и не маскируют
    /// исходную причину отказа; успех — run.compensated. Успех/отмена откат
    /// не запускают.</summary>
    private async Task RunCompensationsAsync(RunContext rc, CancellationToken ct)
    {
        if (!rc.Vars.TryGet("__compensations", out var value)
            || value is not System.Text.Json.Nodes.JsonArray { Count: > 0 } registrations)
            return;
        rc.State.Log("run.compensating", null, $"компенсаций: {registrations.Count}");
        for (var i = registrations.Count - 1; i >= 0; i--)
        {
            if (registrations[i] is not System.Text.Json.Nodes.JsonObject registration)
                continue;
            var nodeId = registration["nodeId"]?.GetValue<string>();
            var subWorkflowId = registration["subWorkflowId"]?.GetValue<string>();
            try
            {
                var nested = subWorkflowId is null
                    ? null
                    : await workflowRepository.GetAsync(subWorkflowId, null, ct);
                if (nested is null)
                    throw new KeyNotFoundException($"сценарий {subWorkflowId} не найден");
                var parameters = registration["params"] as System.Text.Json.Nodes.JsonObject ?? [];
                var options = new RunOptions(
                    TenantId: rc.State.TenantId,
                    UserId: rc.State.UserId,
                    Trigger: null,
                    InitialItems: [new Item(parameters.DeepClone().AsObject())]);
                var nestedState = await ExecuteAsync(nested, options, rc.Depth + 1, ct);
                if (nestedState.Status == RunStatus.Succeeded)
                    rc.State.Log("run.compensated", nodeId, $"суб-сценарий {subWorkflowId}");
                else
                    rc.State.Log("run.compensation_failed", nodeId,
                        $"суб-сценарий {subWorkflowId} → {nestedState.Status}: {nestedState.Error}");
            }
            catch (Exception ex)
            {
                rc.State.Log("run.compensation_failed", nodeId, $"{subWorkflowId}: {ex.Message}");
            }
        }
    }

    private async Task<Dictionary<string, List<JsonObject>>> ExecuteSubWorkflowAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        if (rc.Depth + 1 > MaxSubWorkflowDepth)
            throw new InvalidOperationException(
                $"FLW.SubWorkflow: превышена глубина вложенности ({MaxSubWorkflowDepth})");

        var workflowId = def.Config.Get<string>("workflowId")
            ?? throw new InvalidOperationException("FLW.SubWorkflow: config.workflowId обязателен");
        var nested = await workflowRepository.GetAsync(workflowId, def.Config.Get<string>("version"), ct)
            ?? throw new KeyNotFoundException($"FLW.SubWorkflow: сценарий {workflowId} не найден");

        var input = TakeInputItems(rc, def);
        var nestedOptions = new RunOptions(
            TenantId: rc.State.TenantId,
            UserId: rc.State.UserId,
            Trigger: input.FirstOrDefault(),
            InitialItems: [.. input.Select(json => new Item(CloneJson(json)))]);
        var nestedState = await ExecuteAsync(nested, nestedOptions, rc.Depth + 1, ct);
        if (nestedState.Status != RunStatus.Succeeded)
            throw new InvalidOperationException(
                $"FLW.SubWorkflow: суб-сценарий {workflowId} завершился как {nestedState.Status}: {nestedState.Error}");

        var outputs = new List<JsonObject>();
        foreach (var sinkId in new WorkflowGraph(nested.Nodes, nested.Edges).Sinks)
            foreach (var (_, items) in nestedState.Node(sinkId).Outputs)
                outputs.AddRange(items);
        return new Dictionary<string, List<JsonObject>> { [WorkflowGraph.MainPort] = outputs };
    }

    private async Task<Dictionary<string, List<JsonObject>>> ExecuteTryCatchFinallyAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        var exclude = new HashSet<string>(StringComparer.Ordinal) { def.Id };
        var catchTargets = rc.Graph.OutEdges(def.Id, "catch")
            .Select(e => WorkflowGraph.SplitPort(e.To).Node).ToHashSet(StringComparer.Ordinal);
        var finallyTargets = rc.Graph.OutEdges(def.Id, "finally")
            .Select(e => WorkflowGraph.SplitPort(e.To).Node).ToHashSet(StringComparer.Ordinal);
        exclude.UnionWith(catchTargets);
        exclude.UnionWith(finallyTargets);

        var tryRegion = rc.Graph.RegionFrom(def.Id, "try", exclude);
        var catchRegion = rc.Graph.OutEdges(def.Id, "catch").Count == 0
            ? []
            : rc.Graph.RegionFrom(def.Id, "catch", new HashSet<string>(StringComparer.Ordinal) { def.Id });
        var finallyRegion = rc.Graph.OutEdges(def.Id, "finally").Count == 0
            ? []
            : rc.Graph.RegionFrom(def.Id, "finally", new HashSet<string>(StringComparer.Ordinal) { def.Id });

        var input = TakeInputItems(rc, def);
        var main = new List<JsonObject>();

        var tryResult = await ExecuteRegionAsync(rc, def.Id, tryRegion, input, "try", ct);
        if (tryResult.Failed is { } error)
        {
            var failedNodeId = tryResult.FailedNode ?? def.Id;
            var errorItem = new JsonObject
            {
                ["__error"] = new JsonObject { ["code"] = "NODE_FAILED", ["message"] = error.Message },
                ["runId"] = rc.State.RunId,
                ["blockId"] = failedNodeId,
                ["blockType"] = tryResult.FailedType ?? def.Type,
                ["attempt"] = rc.State.Node(failedNodeId).Attempt,
            };

            var catchResult = await ExecuteRegionAsync(rc, def.Id, catchRegion, [errorItem], "catch", ct);
            if (catchResult.Failed is { } catchError)
                throw new InvalidOperationException(
                    $"FLW.TryCatchFinally: catch-ветвь упала: {catchError.Message}");
            main = catchResult.Outputs;
        }
        else
        {
            main = tryResult.Outputs;
        }

        var finallyResult = await ExecuteRegionAsync(rc, def.Id, finallyRegion, main, "finally", ct);
        if (finallyResult.Failed is { } finallyError)
            throw new InvalidOperationException(
                $"FLW.TryCatchFinally: finally-ветвь упала: {finallyError.Message}");

        return new Dictionary<string, List<JsonObject>> { [WorkflowGraph.MainPort] = main };
    }

    private async Task<Dictionary<string, List<JsonObject>>> ExecuteRetryAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        var region = rc.Graph.RegionFrom(
            def.Id, WorkflowGraph.MainPort, new HashSet<string>(StringComparer.Ordinal) { def.Id });
        var times = def.Config.Get<int?>("times") ?? 3;
        var intervalMs = def.Config.Get<int?>("intervalMs") ?? 100;
        var backoff = def.Config.Get<string>("backoff") ?? "exponential";

        var input = TakeInputItems(rc, def);
        RegionResult result;
        var attempt = 0;
        while (true)
        {
            attempt++;
            foreach (var nodeId in region)
                rc.State.SetNode(nodeId, NodeRunState.PendingState(nodeId));
            result = await ExecuteRegionAsync(rc, def.Id, region, input, "retry", ct);
            if (result.Failed is null || attempt >= times)
                break;
            await Task.Delay(BackoffDelay(backoff, intervalMs, attempt), ct);
        }

        if (result.Failed is not null)
            throw new InvalidOperationException(
                $"FLW.Retry: регион не восстановился за {times} попыток: {result.Failed.Message}");
        return new Dictionary<string, List<JsonObject>> { [WorkflowGraph.MainPort] = result.Outputs };
    }

    private static int BackoffDelay(string backoff, int intervalMs, int attempt)
        => backoff switch
        {
            "fixed" => intervalMs,
            "linear" => intervalMs * attempt,
            _ => intervalMs * (1 << Math.Min(attempt - 1, 8)),
        };


    /// <summary>DB.DbTransaction (§4.1): открыть соединение+транзакцию, исполнить регион-тело
    /// с ambient-транзакцией (SQL-блоки наследуют), commit при успехе / rollback при падении.</summary>
    private async Task<Dictionary<string, List<JsonObject>>> ExecuteDbTransactionAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        var provider = def.Config.Get<string>("provider")
            ?? throw new InvalidOperationException("DB.DbTransaction: config.provider обязателен");
        var credentialRef = def.Config.Get<string>("credential")
            ?? throw new InvalidOperationException("DB.DbTransaction: config.credential обязателен");
        var credential = await services.GetRequiredService<ICredentialResolver>()
            .ResolveAsync(credentialRef, ct);
        var connectionString = credential["connectionString"]
            ?? throw new InvalidOperationException("DB.DbTransaction: в креде нет connectionString");

        var connection = services.GetRequiredService<IDbProviderFactory>()
            .Create(provider, connectionString);
        await connection.OpenAsync(ct);
        var isolation = IsolationLevelOf(def.Config.Get<string>("isolationLevel"));
        var transaction = await connection.BeginTransactionAsync(isolation, ct);
        var region = rc.Graph.RegionFrom(
            def.Id, WorkflowGraph.MainPort, new HashSet<string>(StringComparer.Ordinal) { def.Id });

        var input = TakeInputItems(rc, def);
        RegionResult result;
        using (AmbientDbTransactions.Begin(provider, credentialRef, connection, transaction))
        {
            try
            {
                foreach (var nodeId in region)
                    rc.State.SetNode(nodeId, NodeRunState.PendingState(nodeId));
                result = await ExecuteRegionAsync(rc, def.Id, region, input, "tx", ct);
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        }

        if (result.Failed is not null)
        {
            await transaction.RollbackAsync(ct);
            throw new InvalidOperationException(
                $"DB.DbTransaction: регион упал ({result.Failed.Message}), транзакция откачена");
        }

        await transaction.CommitAsync(ct);
        await connection.DisposeAsync();
        return new Dictionary<string, List<JsonObject>> { [WorkflowGraph.MainPort] = result.Outputs };
    }

    private static System.Data.IsolationLevel IsolationLevelOf(string? level) => level switch
    {
        "readUncommitted" => System.Data.IsolationLevel.ReadUncommitted,
        "repeatableRead" => System.Data.IsolationLevel.RepeatableRead,
        "serializable" => System.Data.IsolationLevel.Serializable,
        "snapshot" => System.Data.IsolationLevel.Snapshot,
        _ => System.Data.IsolationLevel.ReadCommitted,
    };


    /// <summary>FLW.WaitEvent (§4.16): если событие доставлено (resume с payload) —
    /// выпустить его item в main; иначе пауза run с ключом WaitingEventKey.</summary>
    private async Task<Dictionary<string, List<JsonObject>>> ExecuteWaitEventAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        var eventKey = def.Config.Get<string>("eventKey")
            ?? throw new InvalidOperationException("FLW.WaitEvent: config.eventKey обязателен");

        if (rc.Vars.TryGet(WaitVar(def.Id), out var payload) && payload is JsonObject json)
        {
            var input = new List<JsonObject>(TakeInputItems(rc, def)) { CloneJson(json) };
            return new Dictionary<string, List<JsonObject>> { [WorkflowGraph.MainPort] = input };
        }

        rc.State.WaitingNode = def.Id;
        rc.State.WaitingEventKey = eventKey;
        rc.State.Log("run.waiting", def.Id, $"ожидание внешнего события «{eventKey}»");
        throw new RunPausedException();
    }

    /// <summary>INT.ApprovalRequest (§4.16): карточка с кнопками. Пауза до накопления
    /// quorum решений (тикет IFormTicketStore); возобновление — порт = имя решения.</summary>
    private async Task<Dictionary<string, List<JsonObject>>> ExecuteApprovalRequestAsync(
        RunContext rc, GraphNodeDef def, CancellationToken ct)
    {
        var title = def.Config.Get<string>("title") ?? "Согласование";
        var options = (def.Config["options"] as JsonArray)?
            .Select(o => o!.ToString()).ToList() is { Count: > 0 } list
            ? list
            : ["approve", "reject"];
        var quorum = Math.Max(1, def.Config.Get<int?>("quorum") ?? 1);
        var eventKey = "approval:" + def.Id;
        var formStore = services.GetRequiredService<IFormTicketStore>();
        var ticket = await formStore.FindAsync(rc.State.RunId, eventKey, ct);

        if (rc.Vars.TryGet(WaitVar(def.Id), out var payload) && payload is JsonObject decision)
        {
            var chosen = decision["decision"]?.ToString();
            if (chosen is null || !options.Contains(chosen))
                throw new InvalidOperationException(
                    $"INT.ApprovalRequest: неизвестное решение «{chosen}» (варианты: {string.Join(", ", options)})");
            var collected = ticket?.Decisions.Count ?? 1;
            if (collected < quorum)
            {
                rc.State.Log("run.waiting", def.Id,
                    $"решений {collected}/{quorum}: {chosen}, ждём остальных");
                rc.State.WaitingNode = def.Id;      // снова пауза (кворум не собран)
                rc.State.WaitingEventKey = eventKey;
                throw new RunPausedException();
            }

            var input = new List<JsonObject>(TakeInputItems(rc, def)) { CloneJson(decision) };
            return new Dictionary<string, List<JsonObject>> { [chosen] = input };
        }

        if (ticket is null)
        {
            ticket = await formStore.IssueAsync(new FormTicket(
                Token: FormTokenSecurity.NewToken(), Signature: "",
                WorkflowId: rc.State.WorkflowId, RunId: rc.State.RunId, NodeId: def.Id,
                EventKey: eventKey, Kind: "approval", Title: title,
                Fields: [], Options: options, Quorum: quorum,
                Decisions: [], Used: false,
                ExpiresAt: DateTimeOffset.UtcNow.AddMilliseconds(
                    Math.Max(60_000, def.Config.Get<int?>("deadlineMs") ?? 604_800_000))), ct);
            rc.State.Log("run.waiting", def.Id,
                $"карточка согласования «{title}»: /api/v1/approvals/{ticket.Token} (quorum {quorum})");
        }

        rc.State.WaitingNode = def.Id;
        rc.State.WaitingEventKey = eventKey;
        throw new RunPausedException();
    }

    /// <summary>Маркер доставленного внешнего события в run-переменных (§4.16).</summary>
    private static string WaitVar(string nodeId) => "__wait:" + nodeId;

    /// <summary>Исполнение региона (тела контейнера): то же планирование на подмножестве узлов.</summary>
    private async Task<RegionResult> ExecuteRegionAsync(
        RunContext rc, string containerId, IReadOnlyList<string> region,
        IReadOnlyList<JsonObject> seed, string label, CancellationToken ct)
    {
        if (region.Count == 0)
            return new RegionResult(null, null, null, [.. seed]);

        var subset = new HashSet<string>(region, StringComparer.Ordinal);
        var regionRc = rc.ForRegion(subset);
        var entryNodes = region.Where(n => rc.Graph.InEdges(n).Any(e =>
            !subset.Contains(WorkflowGraph.SplitPort(e.From).Node))).ToList();
        foreach (var entry in entryNodes)
            regionRc.AddBuffer(entry, new NodeBuffer(containerId, label, "data", [.. seed]));

        using var gate = new SemaphoreSlim(rc.MaxConcurrency);
        while (true)
        {
            CheckControl(regionRc, ct);
            var pending = PendingNodes(regionRc);
            if (pending.Count == 0)
                break;

            var ready = pending.Where(IsReady(regionRc)).ToList();
            if (ready.Count == 0)
            {
                var changed = ResolveDeadlocks(regionRc);
                pending = PendingNodes(regionRc);
                if (pending.Count == 0)
                    break;
                ready = pending.Where(IsReady(regionRc)).ToList();
                if (ready.Count == 0)
                {
                    if (changed)
                        continue;
                    throw new InvalidOperationException($"контейнер[{label}]: регион заблокирован");
                }
            }

            try
            {
                await Task.WhenAll(ready.Select(node => ExecuteNodeSafelyAsync(regionRc, node, gate, ct)));
            }
            catch (Exception)
            {
                // статусы уже в RunState: соберём результат по упавшим узлам региона
            }
        }

        var outputs = new List<JsonObject>();
        foreach (var sink in region.Where(n => rc.Graph.OutEdges(n)
                     .All(e => !subset.Contains(WorkflowGraph.SplitPort(e.To).Node))))
        {
            var nodeState = rc.State.Node(sink);
            if (nodeState.Status == NodeStatus.Succeeded
                && nodeState.Outputs.TryGetValue(WorkflowGraph.MainPort, out var items))
                outputs.AddRange(items);
        }

        var failed = region
            .Select(n => (NodeId: n, State: rc.State.Node(n)))
            .FirstOrDefault(kv => kv.State.Status == NodeStatus.Failed);
        return failed.NodeId is null
            ? new RegionResult(null, null, null, outputs)
            : new RegionResult(
                new InvalidOperationException(failed.State.Error ?? "ошибка региона"),
                failed.NodeId, rc.Graph.Node(failed.NodeId).Type, outputs);
    }

    /// <summary>Доставка партии узлу: буфер контекста + durable-буфер Run (для pause/resume).</summary>
    private static void Deliver(RunContext rc, string target, NodeBuffer buffer)
    {
        rc.AddBuffer(target, buffer);
        if (rc.Subset is null)
            lock (rc.State.Buffers)
            {
                if (!rc.State.Buffers.TryGetValue(target, out var list))
                {
                    list = [];
                    rc.State.Buffers[target] = list;
                }

                list.Add(buffer);
            }
    }

    private static void SeedTriggers(WorkflowGraph graph, RunContext rc, RunOptions options)
    {
        IReadOnlyList<JsonObject> triggerItems = options.InitialItems is { Count: > 0 } items
            ? [.. items.Select(i => CloneJson(i.Json))]
            : [options.Trigger?.DeepClone().AsObject() ?? new JsonObject()];
        foreach (var node in graph.Nodes.Values.Where(n => n.IsTrigger))
            Deliver(rc, node.Id, new NodeBuffer(node.Id, WorkflowGraph.MainPort, "data", triggerItems));
    }

    private static void CheckControl(RunContext rc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (rc.Control?.CancelRequested == true)
            throw new OperationCanceledException("отмена Run");
        if (rc.Control?.PauseRequested == true)
            throw new RunPausedException();
    }

    private static Dictionary<string, object?> EffectiveParams(
        WorkflowDefinition workflow, RunOptions options)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var param in workflow.Params)
            result[param.Name] = param.Default is null ? null : JsonToClr(param.Default);
        if (options.Environment is { Length: > 0 } environment
            && workflow.Environments?.TryGetValue(environment, out var overrides) == true)
            foreach (var (name, value) in overrides)        // §6: окружение перекрывает дефолты
                result[name] = JsonToClr(value?.DeepClone());
        foreach (var (name, value) in options.Params ?? new Dictionary<string, object?>())
            result[name] = value;                           // явные параметры запуска — сильнее
        return result;
    }

    private static VariableScope SeedVars(WorkflowDefinition workflow)
    {
        var vars = new VariableScope();
        foreach (var variable in workflow.Vars)
            vars.Set(variable.Name, JsonToClr(variable.Value), variable.Scope);
        return vars;
    }

    internal static object? JsonToClr(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.DeepClone(),
    };

    internal static JsonObject CloneJson(JsonObject json) => (JsonObject)json.DeepClone();

    private sealed class RunControl
    {
        public volatile bool CancelRequested;
        public volatile bool PauseRequested;

        /// <summary>B4 (аудит 2026-12-29): сериализация per-node сохранений состояния волны.</summary>
        public readonly SemaphoreSlim SaveGate = new(1, 1);
    }

    private sealed record RegionResult(
        Exception? Failed, string? FailedNode, string? FailedType, List<JsonObject> Outputs);

    /// <summary>Контекст волны: подмножество (регионы контейнеров), буферы, $('Узел')-выходы.</summary>
    private sealed class RunContext(
        WorkflowGraph graph,
        RunState state,
        VariableScope vars,
        RunOptions options,
        int depth,
        int maxConcurrency,
        int executionTimeoutMs)
    {
        private readonly Dictionary<string, List<NodeBuffer>> _buffers = [];

        public WorkflowGraph Graph { get; } = graph;
        public RunState State { get; } = state;
        public VariableScope Vars { get; } = vars;
        public RunOptions Options { get; } = options;
        public int Depth { get; } = depth;
        public int MaxConcurrency { get; } = maxConcurrency;
        /// <summary>S8: executionTimeoutMs сценария — enforcement в RunWavesAsync.</summary>
        public int ExecutionTimeoutMs { get; } = executionTimeoutMs;
        public RunControl? Control { get; set; }
        public HashSet<string>? Subset { get; private set; }
        public bool Resumed { get; init; }
        private Dictionary<string, JsonObject> NodeOutputs { get; set; } = [];

        public RunContext ForRegion(HashSet<string> subset) => new(Graph, State, Vars, Options, Depth, MaxConcurrency, ExecutionTimeoutMs)
        {
            Subset = subset,
            Control = Control,
            NodeOutputs = NodeOutputs,   // $('Узел') общий для корня и регионов
        };

        public List<NodeBuffer> BuffersOf(string nodeId)
        {
            lock (_buffers)
            {
                return [.. _buffers.GetValueOrDefault(nodeId, [])];
            }
        }

        public void AddBuffer(string nodeId, NodeBuffer buffer)
        {
            lock (_buffers)
            {
                if (!_buffers.TryGetValue(nodeId, out var list))
                {
                    list = [];
                    _buffers[nodeId] = list;
                }

                list.Add(buffer);
            }
        }

        public void ClearBuffers(string nodeId)
        {
            lock (_buffers)
            {
                _buffers.Remove(nodeId);
            }
        }

        public void PublishOutputs(string nodeId, Dictionary<string, List<JsonObject>> outputs)
        {
            lock (NodeOutputs)
            {
                var all = new JsonArray();
                JsonObject? first = null;
                foreach (var (_, items) in outputs.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    foreach (var item in items)
                    {
                        if (first is null)
                            first = item;
                        all.Add(new JsonObject { ["json"] = CloneJson(item) });
                    }

                var shape = new JsonObject
                {
                    ["item"] = first is null ? null : new JsonObject { ["json"] = CloneJson(first) },
                    ["items"] = all,
                };
                NodeOutputs[nodeId] = shape;
                var def = Graph.Node(nodeId);
                if (!string.IsNullOrEmpty(def.Title))
                    NodeOutputs[def.Title] = shape;
            }
        }

        /// <summary>После resume: восстановить $('Узел') из сохранённых состояний узлов.</summary>
        public void RebuildNodeOutputs()
        {
            foreach (var (nodeId, nodeState) in State.NodeStates.Where(kv =>
                         kv.Value.Status == NodeStatus.Succeeded))
                PublishOutputs(nodeId, nodeState.Outputs);
        }

        public IReadOnlyDictionary<string, JsonObject> NodeOutputsSnapshot()
        {
            lock (NodeOutputs)
            {
                return new Dictionary<string, JsonObject>(NodeOutputs, StringComparer.Ordinal);
            }
        }

        public IReadOnlyDictionary<string, object?> ParamsSnapshot()
            => new Dictionary<string, object?>(State.Params, StringComparer.Ordinal);
    }
}

/// <summary>Сигнал паузы между узлами: буферы остаются в RunState (§8 pause/resume).</summary>
public sealed class RunPausedException : Exception
{
    public RunPausedException() : base("Run приостановлен") { }
}
