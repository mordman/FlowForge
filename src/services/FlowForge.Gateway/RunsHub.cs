using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace FlowForge.Gateway;

/// <summary>/hubs/runs (§14): клиент подписывается на события запуска группой run-{id}.</summary>
[AllowAnonymous]
public sealed class RunsHub : Hub
{
    public const string Route = "/hubs/runs";

    public static string GroupName(string runId) => $"run-{runId}";

    public Task Subscribe(string runId)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        return Groups.AddToGroupAsync(Context.ConnectionId, GroupName(runId));
    }
}
