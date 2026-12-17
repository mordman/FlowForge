using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>/hubs/agent (§8, M4.2): reverse-tunnel — агент подключается сам,
/// регистрирует устройства; Gateway шлёт ExecuteCommand на связь агента,
/// результат возвращается методом Result (корреляция по CommandId).</summary>
[AllowAnonymous]
public sealed class AgentHub(AgentRegistry registry, IAgentCommandDispatcher dispatcher) : Hub
{
    public const string Route = "/hubs/agent";

    public Task Register(string agentId, string location, List<AgentDeviceInfo> devices)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        registry.Register(Context.ConnectionId, agentId, location, devices);
        return Task.CompletedTask;
    }

    public Task Heartbeat()
    {
        registry.Heartbeat(Context.ConnectionId);
        return Task.CompletedTask;
    }

    public Task Result(HardwareCommandResult result) => dispatcher.CompleteAsync(result);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Unregister(Context.ConnectionId);
        return Task.CompletedTask;
    }
}

/// <summary>Диспетчер HW-команд агентам: запрос-ответ через SignalR с таймаутом.</summary>
public interface IAgentCommandDispatcher
{
    Task<HardwareCommandResult> SendAsync(
        string connectionId, HardwareCommand command, CancellationToken ct = default);

    Task CompleteAsync(HardwareCommandResult result);
}

/// <summary>Реализация на AgentHub: агенту уходит ExecuteCommand, ответ — Result.</summary>
public sealed class AgentCommandDispatcher(IHubContext<AgentHub> hub) : IAgentCommandDispatcher
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HardwareCommandResult>> _pending = new();

    public async Task<HardwareCommandResult> SendAsync(
        string connectionId, HardwareCommand command, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<HardwareCommandResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[command.CommandId] = tcs;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ResponseTimeout);
        using var registration = cts.Token.Register(() => tcs.TrySetResult(
            new HardwareCommandResult(command.CommandId, false, null, "таймаут ожидания DeviceAgent")));
        try
        {
            await hub.Clients.Client(connectionId).SendAsync("ExecuteCommand", command, cts.Token);
            return await tcs.Task;
        }
        catch (OperationCanceledException)
        {
            return new HardwareCommandResult(
                command.CommandId, false, null, "таймаут доставки команды DeviceAgent");
        }
        catch (Exception ex)
        {
            return new HardwareCommandResult(
                command.CommandId, false, null, $"агент недоступен: {ex.Message}");
        }
        finally
        {
            _pending.TryRemove(command.CommandId, out _);
        }
    }

    public Task CompleteAsync(HardwareCommandResult result)
    {
        if (_pending.TryRemove(result.CommandId, out var tcs))
            tcs.TrySetResult(result);
        return Task.CompletedTask;
    }
}
