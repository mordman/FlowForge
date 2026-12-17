using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace FlowForge.Gateway;

/// <summary>/hubs/chat (§4.16): виджет подписывается на сессию группой chat-{id};
/// сценарий публикует INT.ChatMessage через IChatNotifier — потоковый ответ.</summary>
[AllowAnonymous]
public sealed class ChatHub : Hub
{
    public const string Route = "/hubs/chat";

    public static string GroupName(string sessionId) => $"chat-{sessionId}";

    public Task Subscribe(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        return Groups.AddToGroupAsync(Context.ConnectionId, GroupName(sessionId));
    }
}

/// <summary>Публикация сообщений чата в SignalR-группу сессии (ко-хост §8).</summary>
public sealed class SignalRChatNotifier(IHubContext<ChatHub> hub) : FlowForge.Blocks.IChatNotifier
{
    public Task PublishAsync(
        string sessionId, FlowForge.Blocks.ChatMessage message, CancellationToken ct = default)
        => hub.Clients.Group(ChatHub.GroupName(sessionId)).SendAsync("message", new
        {
            sessionId,
            role = message.Role,
            text = message.Text,
            fileRef = message.FileRef,
            at = message.EffectiveAt,
        }, ct);
}
