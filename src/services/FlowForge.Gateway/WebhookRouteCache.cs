namespace FlowForge.Gateway;

/// <summary>
/// Follow-up B (M4): кеш вебхук-маршрутов. Раньше каждый вебхук и запрос GET /webhooks
/// перечитывали все сценарии и все узлы из БД (ListWebhookRoutesAsync). Теперь TTL 5 c +
/// явная инвалидация в эндпоинтах сохранения сценариев (POST/PUT /workflows, import,
/// sync/import, instantiate, activate) — свежесть маршрутов при записи гарантируется,
/// TTL покрывает внешних писателей (SubWorkflow/миграции).
/// </summary>
public sealed class WebhookRouteCache
{
    private readonly object _sync = new();
    private IReadOnlyList<WebhookRouteDto>? _routes;
    private DateTimeOffset _expiresAt;

    public async Task<IReadOnlyList<WebhookRouteDto>> GetOrLoadAsync(
        Func<Task<IReadOnlyList<WebhookRouteDto>>> loader, CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_routes is not null && DateTimeOffset.UtcNow < _expiresAt)
                return _routes;
        }

        var routes = await loader();
        lock (_sync)
        {
            _routes = routes;
            _expiresAt = DateTimeOffset.UtcNow.AddSeconds(5);
        }
        return routes;
    }

    /// <summary>Явная инвалидация при сохранении сценария — маршруты пересчитаются на следующем запросе.</summary>
    public void Invalidate()
    {
        lock (_sync)
        {
            _routes = null;
        }
    }
}
