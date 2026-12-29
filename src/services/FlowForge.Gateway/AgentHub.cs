using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using FlowForge.Blocks;

namespace FlowForge.Gateway;

/// <summary>/hubs/agent (§8, M4.2): reverse-tunnel — агент подключается сам,
/// регистрирует устройства; Gateway шлёт ExecuteCommand на связь агента,
/// результат возвращается методом Result (корреляция по CommandId).
/// K4 (аудит 2026-12-29): [AllowAnonymous] убран — в keycloak/test хаб требует авторизацию
/// (RequireAuthorization на маппинге в Program.cs): аноним не может зарегистрироваться
/// DeviceAgent'ом и перехватывать ExecuteCommand (печать/скан/USB-команды). none — dev-паритет.
/// Дополнительно: Authentication:AgentToken (статический токен) — если задан, Register обязан
/// предъявить его (?agentToken=…); Result принимается только от зарегистрированных агентов.</summary>
public sealed class AgentHub(
    AgentRegistry registry,
    IAgentCommandDispatcher dispatcher,
    IConfiguration config) : Hub
{
    public const string Route = "/hubs/agent";

    public Task Register(string agentId, string location, List<AgentDeviceInfo> devices)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        // K4: статический токен агента (Authentication:AgentToken) — обязателен, если задан;
        // защищает регистрацию и в none-режиме (агентам не нужен пользовательский JWT)
        var expected = config["Authentication:AgentToken"];
        if (!string.IsNullOrWhiteSpace(expected))
        {
            var provided = Context.GetHttpContext()?.Request.Query["agentToken"].ToString();
            if (string.IsNullOrWhiteSpace(provided) || !FixedTimeEquals(provided, expected))
                throw new HubException("AGENT_TOKEN_INVALID: задайте ?agentToken=… (Authentication:AgentToken)");
        }
        registry.Register(Context.ConnectionId, agentId, location, devices);
        return Task.CompletedTask;
    }

    public Task Heartbeat()
    {
        registry.Heartbeat(Context.ConnectionId);
        return Task.CompletedTask;
    }

    /// <summary>K4: результаты команд принимаем только от зарегистрированных агентов —
    /// неавторизованная связь не подменяет Result чужих команд.</summary>
    public Task Result(HardwareCommandResult result)
        => registry.IsRegistered(Context.ConnectionId)
            ? dispatcher.CompleteAsync(result)
            : throw new HubException("AGENT_NOT_REGISTERED");

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Unregister(Context.ConnectionId);
        return Task.CompletedTask;
    }

    private static bool FixedTimeEquals(string a, string b)
        => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a)),
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b)));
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
