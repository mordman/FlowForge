using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using FlowForge.GraphEngine;

namespace FlowForge.Gateway;

/// <summary>/hubs/runs (§14): клиент подписывается на события запуска группой run-{id}.
/// S3 (аудит 2026-12-29): анонимная подписка убрана — в keycloak/test хаб требует авторизацию
/// (RequireAuthorization на маппинге в Program.cs); Subscribe проверяет видимость run'а
/// (H3-паритет REST: свой UserId либо админ тенанта). none — dev-паритет M0–M6.</summary>
public sealed class RunsHub(IRunStore store, IConfiguration config) : Hub
{
    public const string Route = "/hubs/runs";

    public static string GroupName(string runId) => $"run-{runId}";

    public async Task Subscribe(string runId)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        // S3: runId публично фигурирует в URL вебхуков — подписка на чужой запуск запрещена.
        // Если run ещё не создан (гонка старта: 202 вернулся раньше первого SaveAsync) —
        // подписку разрешаем: событий у несуществующего run всё равно не будет.
        var state = await store.GetAsync(runId);
        if (state is not null)
        {
            var tenantId = config["FlowForge:TenantId"] ?? "default";
            var http = Context.GetHttpContext();
            var user = http is null ? null : RbacUser.From(http);
            if (user is not null)
            {
                var isAdmin = user.Roles.Contains("admin", StringComparer.OrdinalIgnoreCase);
                if (state.TenantId != tenantId || (!isAdmin && state.UserId != user.Id))
                    throw new HubException($"run {runId} не найден");   // не раскрываем существование
            }
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(runId));
    }
}
