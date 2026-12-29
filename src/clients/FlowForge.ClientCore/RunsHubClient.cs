// SignalR /hubs/runs (§14) — live-события запуска для MAUI-клиента.
using Microsoft.AspNetCore.SignalR.Client;

namespace FlowForge.ClientCore;

public sealed class RunsHubClient : IAsyncDisposable
{
    private HubConnection? _connection;
    private Task? _starting;
    private readonly string _baseUrl;
    private readonly Func<string?>? _tokenProvider;   // B10/K4: токен хаба в keycloak-режиме
    private readonly Dictionary<string, HashSet<Action<RunEventSignalr>>> _listeners = [];

    public RunsHubClient(string baseUrl, Func<string?>? tokenProvider = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _tokenProvider = tokenProvider;
    }

    public HubConnectionState State => _connection?.State ?? HubConnectionState.Disconnected;

    private HubConnection EnsureConnection()
    {
        if (_connection is not null) return _connection;
        _connection = new HubConnectionBuilder()
            .WithUrl($"{_baseUrl}/hubs/runs", options =>
            {
                // K4/S3 (аудит 2026-12-29): хаб в keycloak-режиме требует авторизацию —
                // токен прилагается к соединению (access_token, JwtBearer читает его из query)
                if (_tokenProvider is not null)
                    options.AccessTokenProvider = () => Task.FromResult(_tokenProvider());
            })
            .WithAutomaticReconnect(new[] { TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) })   // §10: ретраи с ростом пауз
            .Build();
        _connection.On<RunEventSignalr>("run-event", ev =>
        {
            if (_listeners.TryGetValue(ev.RunId, out var set))
                foreach (var listener in set) listener(ev);
        });
        // Авто-reconnect выдаёт новый connectionId: группы run-{id} на сервере не
        // восстанавливаются — после переподключения активные подписки повторяются.
        _connection.Reconnected += _ => ResubscribeAllAsync();
        return _connection;
    }

    private async Task ResubscribeAllAsync()
    {
        if (_connection is null) return;
        foreach (var runId in _listeners.Keys.ToList())
        {
            try { await _connection.SendAsync("Subscribe", runId); }
            catch { /* повторим при следующей подписке или reconnect */ }
        }
    }

    public async Task SubscribeAsync(string runId, Action<RunEventSignalr> listener, CancellationToken ct = default)
    {
        if (!_listeners.TryGetValue(runId, out var set))
        {
            set = [];
            _listeners[runId] = set;
        }
        set.Add(listener);

        var connection = EnsureConnection();
        // Единый старт для параллельных подписок: вторая SubscribeAsync в состоянии
        // Connecting не вызывает SendAsync в неоткрытое соединение (гонка start/send).
        if (connection.State == HubConnectionState.Disconnected)
            _starting = connection.StartAsync(ct);
        if (_starting is not null)
            await _starting;
        await connection.SendAsync("Subscribe", runId, ct);
    }

    public void Unsubscribe(string runId, Action<RunEventSignalr> listener)
    {
        if (_listeners.TryGetValue(runId, out var set))
        {
            set.Remove(listener);
            if (set.Count == 0) _listeners.Remove(runId);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listeners.Clear();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
            _starting = null;
        }
    }
}
